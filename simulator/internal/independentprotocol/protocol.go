// Package independentprotocol is the public synthetic codec for the
// independent-control peer. It carries bytes and shapes only; it assigns no
// business meaning to a frame.
package independentprotocol

import (
	"bytes"
	"crypto/hmac"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"reflect"
	"slices"
	"strings"
	"time"
	"unicode/utf8"
)

const (
	ContractVersion  = "independent-control-tcp-v1"
	MaximumBodyBytes = 64 * 1024
	SourceTimeLayout = "2006-01-02T15:04:05.0000000Z"

	ChannelControl = "control"
	ChannelData    = "data"

	KindHello              = "Hello"
	KindChallenge          = "Challenge"
	KindAuthenticate       = "Authenticate"
	KindAuthenticated      = "Authenticated"
	KindHeartbeat          = "Heartbeat"
	KindSubscribe          = "Subscribe"
	KindControlStatement   = "ControlStatement"
	KindHistoryUnavailable = "HistoryUnavailable"
	KindStatementReceipt   = "StatementReceipt"
	KindTransferStart      = "TransferStart"
	KindItemSnapshot       = "ItemSnapshot"
	KindTransferStop       = "TransferStop"
	KindRequestOutcome     = "RequestOutcome"
	KindProtocolError      = "ProtocolError"

	StatementIntercept    = "InterceptBeforeDp2"
	StatementRetrieve     = "RetrieveAfterDp2"
	StatementCancellation = "Cancellation"

	ResultRecorded  = "Recorded"
	ResultDuplicate = "Duplicate"
	ResultConflict  = "Conflict"
	ResultRejected  = "Rejected"

	EvidencePresent = "Present"
	EvidenceAbsent  = "Absent"
)

// ConsumerKinds and PeerKinds close the vocabulary of each channel direction.
var (
	ConsumerKinds = map[string][]string{
		ChannelControl: {KindHello, KindAuthenticate, KindHeartbeat, KindSubscribe, KindStatementReceipt},
		ChannelData:    {KindHello, KindAuthenticate, KindHeartbeat, KindTransferStart, KindItemSnapshot, KindTransferStop},
	}
	PeerKinds = map[string][]string{
		ChannelControl: {KindChallenge, KindAuthenticated, KindHeartbeat, KindControlStatement, KindHistoryUnavailable, KindRequestOutcome, KindProtocolError},
		ChannelData:    {KindChallenge, KindAuthenticated, KindHeartbeat, KindRequestOutcome, KindProtocolError},
	}
)

// Error is a closed protocol failure. Code is part of the public vocabulary.
type Error struct {
	Code   string
	Detail string
}

func (failure *Error) Error() string { return failure.Code + ": " + failure.Detail }

func fail(code, format string, arguments ...any) *Error {
	return &Error{Code: code, Detail: fmt.Sprintf(format, arguments...)}
}

type Envelope struct {
	ContractVersion string          `json:"contractVersion"`
	Channel         string          `json:"channel"`
	MessageKind     string          `json:"messageKind"`
	MessageID       string          `json:"messageId"`
	InResponseTo    *string         `json:"inResponseTo"`
	PeerEpoch       uint64          `json:"peerEpoch"`
	SourceSequence  uint64          `json:"sourceSequence"`
	SourceTime      string          `json:"sourceTime"`
	PayloadHash     string          `json:"payloadHash"`
	Body            json.RawMessage `json:"body"`
}

type Empty struct{}

type Hello struct {
	Principal     string `json:"principal"`
	ConsumerNonce string `json:"consumerNonce"`
}

type Challenge struct {
	PeerNonce string `json:"peerNonce"`
	PeerProof string `json:"peerProof"`
}

type Authenticate struct {
	ConsumerProof string `json:"consumerProof"`
}

type Authenticated struct {
	SessionID           string `json:"sessionId"`
	HeartbeatIntervalMs int64  `json:"heartbeatIntervalMs"`
	HeartbeatTimeoutMs  int64  `json:"heartbeatTimeoutMs"`
}

type Subscribe struct {
	PeerEpoch           uint64 `json:"peerEpoch"`
	LastAppliedSequence uint64 `json:"lastAppliedSequence"`
}

// Statement is one immutable attributed authority statement. Its kind names
// the requested regime; it never reports where the item is.
type Statement struct {
	StatementID        string  `json:"statementId"`
	StatementKind      string  `json:"statementKind"`
	SourceAuthority    string  `json:"sourceAuthority"`
	HandlingCaseID     string  `json:"handlingCaseId"`
	TransitID          string  `json:"transitId"`
	EvidenceVersion    uint64  `json:"evidenceVersion"`
	ActionTime         string  `json:"actionTime"`
	ValidFrom          string  `json:"validFrom"`
	ValidUntil         *string `json:"validUntil"`
	CancelsStatementID *string `json:"cancelsStatementId"`
}

type StatementReceipt struct {
	StatementID string `json:"statementId"`
}

type TransferStart struct {
	TransferID    string `json:"transferId"`
	DeclaredItems uint64 `json:"declaredItems"`
}

type ItemSnapshot struct {
	TransferID        string  `json:"transferId"`
	HandlingCaseID    string  `json:"handlingCaseId"`
	TransitID         string  `json:"transitId"`
	SnapshotRevision  uint64  `json:"snapshotRevision"`
	EvidenceState     string  `json:"evidenceState"`
	EvidenceReference *string `json:"evidenceReference"`
}

type TransferStop struct {
	TransferID string `json:"transferId"`
}

type RequestOutcome struct {
	Result         string  `json:"result"`
	Detail         string  `json:"detail"`
	OriginalResult *string `json:"originalResult"`
}

type HistoryUnavailable struct {
	Detail string `json:"detail"`
}

type ProtocolError struct {
	Code string `json:"code"`
}

// Proof binds a role, a channel, and both nonces, so a proof captured from one
// channel or direction is useless on another.
func Proof(key []byte, role, channel, principal, consumerNonce, peerNonce string) string {
	mac := hmac.New(sha256.New, key)
	mac.Write([]byte(strings.Join([]string{ContractVersion, role, channel, principal, consumerNonce, peerNonce}, "\n")))
	return hex.EncodeToString(mac.Sum(nil))
}

func NewEnvelope(channel, kind, messageID string, inResponseTo *string, epoch, sequence uint64, at time.Time, body any) (Envelope, error) {
	payload, err := json.Marshal(body)
	if err != nil {
		return Envelope{}, err
	}
	return Envelope{
		ContractVersion: ContractVersion, Channel: channel, MessageKind: kind, MessageID: messageID,
		InResponseTo: inResponseTo, PeerEpoch: epoch, SourceSequence: sequence,
		SourceTime: at.UTC().Format(SourceTimeLayout), PayloadHash: hashBody(payload), Body: payload,
	}, nil
}

// EncodeFrame returns one length prefix plus body as a single buffer.
func EncodeFrame(envelope Envelope) ([]byte, error) {
	content, err := json.Marshal(envelope)
	if err != nil {
		return nil, err
	}
	if len(content) > MaximumBodyBytes {
		return nil, fail("oversize_frame", "outgoing frame is %d bytes", len(content))
	}
	return append(binary.BigEndian.AppendUint32(nil, uint32(len(content))), content...), nil
}

// ReadFrame reads and validates one frame. Transport failures are returned
// unwrapped enough for errors.As and errors.Is; contract failures are *Error.
func ReadFrame(source io.Reader) (Envelope, error) {
	var prefix [4]byte
	if _, err := io.ReadFull(source, prefix[:]); err != nil {
		if errors.Is(err, io.ErrUnexpectedEOF) {
			return Envelope{}, fail("truncated_frame", "stream ended inside the length prefix")
		}
		return Envelope{}, err
	}
	length := binary.BigEndian.Uint32(prefix[:])
	switch {
	case length == 0:
		return Envelope{}, fail("zero_length_frame", "empty frame")
	case length > MaximumBodyBytes:
		return Envelope{}, fail("oversize_frame", "declared %d bytes", length)
	}
	content := make([]byte, length)
	if _, err := io.ReadFull(source, content); err != nil {
		if errors.Is(err, io.EOF) || errors.Is(err, io.ErrUnexpectedEOF) {
			return Envelope{}, fail("truncated_frame", "stream ended inside the frame body")
		}
		return Envelope{}, err
	}
	return decodeEnvelope(content)
}

func decodeEnvelope(content []byte) (Envelope, error) {
	var envelope Envelope
	if err := decodeObject(content, &envelope); err != nil {
		return Envelope{}, err
	}
	if envelope.ContractVersion != ContractVersion {
		return Envelope{}, fail("unsupported_version", "%q", envelope.ContractVersion)
	}
	if envelope.MessageID == "" {
		return Envelope{}, fail("invalid_field", "messageId is empty")
	}
	if !knownKind(envelope.MessageKind) {
		return Envelope{}, fail("unknown_kind", "%q", envelope.MessageKind)
	}
	if parsed, err := time.Parse(SourceTimeLayout, envelope.SourceTime); err != nil || parsed.Format(SourceTimeLayout) != envelope.SourceTime {
		return Envelope{}, fail("invalid_field", "sourceTime is not canonical UTC")
	}
	if hashBody(envelope.Body) != envelope.PayloadHash {
		return Envelope{}, fail("payload_hash_mismatch", "message %q", envelope.MessageID)
	}
	return envelope, nil
}

func DecodeBody[T any](envelope Envelope) (T, error) {
	var body T
	err := decodeObject(envelope.Body, &body)
	return body, err
}

func hashBody(body []byte) string {
	digest := sha256.Sum256(body)
	return hex.EncodeToString(digest[:])
}

func knownKind(kind string) bool {
	for _, directions := range []map[string][]string{ConsumerKinds, PeerKinds} {
		for _, kinds := range directions {
			if slices.Contains(kinds, kind) {
				return true
			}
		}
	}
	return false
}

// decodeObject requires exactly the declared properties of a flat struct.
// encoding/json alone would accept duplicates, case variants, and omissions,
// and an omitted field must never be read as a business value.
func decodeObject(content []byte, destination any) error {
	if !utf8.Valid(content) {
		return fail("invalid_utf8", "frame text is not UTF-8")
	}
	decoder := json.NewDecoder(bytes.NewReader(content))
	if token, err := decoder.Token(); err != nil || token != json.Delim('{') {
		return fail("malformed_json", "expected one object")
	}
	values := make(map[string]json.RawMessage)
	for decoder.More() {
		token, err := decoder.Token()
		if err != nil {
			return fail("malformed_json", "%v", err)
		}
		name, ok := token.(string)
		if !ok {
			return fail("malformed_json", "property name is not text")
		}
		if _, duplicate := values[name]; duplicate {
			return fail("duplicate_property", "%q", name)
		}
		var value json.RawMessage
		if err := decoder.Decode(&value); err != nil {
			return fail("malformed_json", "%v", err)
		}
		values[name] = value
	}
	if _, err := decoder.Token(); err != nil {
		return fail("malformed_json", "%v", err)
	}
	if _, err := decoder.Token(); !errors.Is(err, io.EOF) {
		return fail("malformed_json", "trailing content")
	}

	target := reflect.ValueOf(destination).Elem()
	for index := range target.NumField() {
		name := target.Type().Field(index).Tag.Get("json")
		value, present := values[name]
		if !present {
			return fail("missing_field", "%q", name)
		}
		field := target.Field(index)
		if bytes.Equal(value, []byte("null")) && field.Kind() != reflect.Pointer {
			return fail("invalid_field", "%q is null", name)
		}
		if err := json.Unmarshal(value, field.Addr().Interface()); err != nil {
			return fail("invalid_field", "%q: %v", name, err)
		}
		delete(values, name)
	}
	for name := range values {
		return fail("unknown_field", "%q", name)
	}
	return nil
}
