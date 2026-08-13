package postalprotocol

import (
	"bufio"
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"slices"
	"sync"
	"time"
)

const (
	ContractVersion  = "postal-tcp-v1"
	MaximumBodyBytes = 64 * 1024
	utcRoundTrip     = "2006-01-02T15:04:05.0000000Z"
)

var knownKinds = []string{
	"PreparePostalRoute",
	"ClearPostalRoute",
	"GetPostalOperationStatus",
	"PostalOperationStatus",
	"SubscribeObservations",
	"PostalObservation",
	"ObservationHistoryUnavailable",
	"ProtocolError",
}

type Envelope struct {
	ContractVersion       string          `json:"contractVersion"`
	MessageKind           string          `json:"messageKind"`
	RequestMessageID      string          `json:"requestMessageId"`
	ResponseCorrelationID *string         `json:"responseCorrelationId"`
	TargetOperationID     *string         `json:"targetOperationId"`
	OwnerEpoch            uint64          `json:"ownerEpoch"`
	PostalDeviceEpoch     uint64          `json:"postalDeviceEpoch"`
	SourceSequence        uint64          `json:"sourceSequence"`
	SourceTime            string          `json:"sourceTime"`
	CanonicalPayloadHash  string          `json:"canonicalPayloadHash"`
	Body                  json.RawMessage `json:"body"`
}

type RouteCommand struct {
	PostalSortCaseID string `json:"postalSortCaseId"`
	RouteIntentID    string `json:"routeIntentId"`
	CaseRevision     int64  `json:"caseRevision"`
	PhysicalPort     uint16 `json:"physicalPort"`
	ExceptionRoute   bool   `json:"exceptionRoute"`
}

type Status struct {
	Status                string `json:"status"`
	Detail                string `json:"detail"`
	AppliedDeviceEpoch    uint64 `json:"appliedDeviceEpoch"`
	AppliedSourceSequence uint64 `json:"appliedSourceSequence"`
}

type Subscribe struct {
	LastAppliedDeviceEpoch    uint64 `json:"lastAppliedDeviceEpoch"`
	LastAppliedSourceSequence uint64 `json:"lastAppliedSourceSequence"`
}

type Observation struct {
	ObservationID      string  `json:"observationId"`
	OperationID        *string `json:"operationId"`
	OperationStatus    *string `json:"operationStatus"`
	RecognitionOutcome *string `json:"recognitionOutcome"`
	PostalIdentifier   *string `json:"postalIdentifier"`
	RoutingCode        *string `json:"routingCode"`
	AcceptedPort       *uint16 `json:"acceptedPort"`
	ControllerReady    bool    `json:"controllerReady"`
	ControllerFault    bool    `json:"controllerFault"`
	FullChute          bool    `json:"fullChute"`
}

type Connection struct {
	connection net.Conn
	reader     *bufio.Reader
	writeMu    sync.Mutex
	timeout    time.Duration
}

func NewConnection(connection net.Conn, timeout time.Duration) *Connection {
	return &Connection{connection: connection, reader: bufio.NewReader(connection), timeout: timeout}
}

func (connection *Connection) Read() (Envelope, error) {
	if err := connection.connection.SetReadDeadline(time.Now().Add(connection.timeout)); err != nil {
		return Envelope{}, err
	}
	return ReadFrame(connection.reader)
}

func (connection *Connection) Write(envelope Envelope) error {
	connection.writeMu.Lock()
	defer connection.writeMu.Unlock()
	if err := connection.connection.SetWriteDeadline(time.Now().Add(connection.timeout)); err != nil {
		return err
	}
	return WriteFrame(connection.connection, envelope)
}

func ReadFrame(source io.Reader) (Envelope, error) {
	var prefix [4]byte
	if _, err := io.ReadFull(source, prefix[:]); err != nil {
		return Envelope{}, fmt.Errorf("read length prefix: %w", err)
	}
	length := binary.BigEndian.Uint32(prefix[:])
	if length == 0 {
		return Envelope{}, errors.New("zero-length frame")
	}
	if length > MaximumBodyBytes {
		return Envelope{}, errors.New("oversize frame")
	}
	body := make([]byte, length)
	if _, err := io.ReadFull(source, body); err != nil {
		return Envelope{}, fmt.Errorf("stalled or truncated body: %w", err)
	}
	if !json.Valid(body) {
		return Envelope{}, errors.New("invalid UTF-8, trailing JSON, or malformed JSON")
	}
	if err := rejectDuplicateProperties(body); err != nil {
		return Envelope{}, err
	}
	var envelope Envelope
	if err := decodeStrict(body, &envelope); err != nil {
		return Envelope{}, err
	}
	if err := envelope.Validate(); err != nil {
		return Envelope{}, err
	}
	return envelope, nil
}

func WriteFrame(destination io.Writer, envelope Envelope) error {
	if err := envelope.Validate(); err != nil {
		return err
	}
	body, err := json.Marshal(envelope)
	if err != nil {
		return err
	}
	if len(body) == 0 || len(body) > MaximumBodyBytes {
		return errors.New("outgoing frame size invalid")
	}
	var prefix [4]byte
	binary.BigEndian.PutUint32(prefix[:], uint32(len(body)))
	if _, err := destination.Write(prefix[:]); err != nil {
		return err
	}
	_, err = destination.Write(body)
	return err
}

func NewEnvelope(kind, requestID string, correlationID, operationID *string, ownerEpoch, deviceEpoch, sourceSequence uint64, body any) (Envelope, error) {
	payload, err := json.Marshal(body)
	if err != nil {
		return Envelope{}, err
	}
	hash, err := HashPayload(payload)
	if err != nil {
		return Envelope{}, err
	}
	return Envelope{
		ContractVersion: ContractVersion, MessageKind: kind, RequestMessageID: requestID,
		ResponseCorrelationID: correlationID, TargetOperationID: operationID,
		OwnerEpoch: ownerEpoch, PostalDeviceEpoch: deviceEpoch, SourceSequence: sourceSequence,
		SourceTime: time.Now().UTC().Format(utcRoundTrip), CanonicalPayloadHash: hash, Body: payload,
	}, nil
}

func DecodeBody[T any](envelope Envelope) (T, error) {
	var body T
	if err := decodeStrict(envelope.Body, &body); err != nil {
		return body, err
	}
	return body, nil
}

func HashPayload(payload []byte) (string, error) {
	if err := rejectDuplicateProperties(payload); err != nil {
		return "", err
	}
	decoder := json.NewDecoder(bytes.NewReader(payload))
	decoder.UseNumber()
	var value any
	if err := decoder.Decode(&value); err != nil {
		return "", err
	}
	if err := requireEOF(decoder); err != nil {
		return "", err
	}
	canonical, err := json.Marshal(value)
	if err != nil {
		return "", err
	}
	digest := sha256.Sum256(canonical)
	return hex.EncodeToString(digest[:]), nil
}

func (envelope Envelope) Validate() error {
	if envelope.ContractVersion != ContractVersion {
		return fmt.Errorf("unsupported contract version %q", envelope.ContractVersion)
	}
	if !slices.Contains(knownKinds, envelope.MessageKind) {
		return fmt.Errorf("unknown message kind %q", envelope.MessageKind)
	}
	if envelope.RequestMessageID == "" || envelope.SourceTime == "" || len(envelope.CanonicalPayloadHash) != 64 {
		return errors.New("required envelope field missing")
	}
	parsed, err := time.Parse(utcRoundTrip, envelope.SourceTime)
	if err != nil || parsed.Location() != time.UTC || parsed.Format(utcRoundTrip) != envelope.SourceTime {
		return errors.New("source time must use the canonical UTC round-trip representation")
	}
	hash, err := HashPayload(envelope.Body)
	if err != nil {
		return err
	}
	if hash != envelope.CanonicalPayloadHash {
		return errors.New("canonical payload hash mismatch")
	}
	return nil
}

func decodeStrict(data []byte, destination any) error {
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(destination); err != nil {
		return err
	}
	return requireEOF(decoder)
}

func requireEOF(decoder *json.Decoder) error {
	if err := decoder.Decode(&struct{}{}); err != io.EOF {
		if err == nil {
			return errors.New("trailing JSON value")
		}
		return err
	}
	return nil
}

func rejectDuplicateProperties(data []byte) error {
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.UseNumber()
	if err := scanValue(decoder); err != nil {
		return err
	}
	return requireEOF(decoder)
}

func scanValue(decoder *json.Decoder) error {
	token, err := decoder.Token()
	if err != nil {
		return err
	}
	delimiter, ok := token.(json.Delim)
	if !ok {
		return nil
	}
	switch delimiter {
	case '{':
		seen := make(map[string]struct{})
		for decoder.More() {
			propertyToken, err := decoder.Token()
			if err != nil {
				return err
			}
			property, ok := propertyToken.(string)
			if !ok {
				return errors.New("object property is not a string")
			}
			if _, duplicate := seen[property]; duplicate {
				return fmt.Errorf("duplicate JSON property %q", property)
			}
			seen[property] = struct{}{}
			if err := scanValue(decoder); err != nil {
				return err
			}
		}
		closing, err := decoder.Token()
		if err != nil || closing != json.Delim('}') {
			return errors.New("unterminated JSON object")
		}
	case '[':
		for decoder.More() {
			if err := scanValue(decoder); err != nil {
				return err
			}
		}
		closing, err := decoder.Token()
		if err != nil || closing != json.Delim(']') {
			return errors.New("unterminated JSON array")
		}
	default:
		return errors.New("unexpected JSON delimiter")
	}
	return nil
}
