package main

import (
	"bufio"
	"bytes"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"slices"
	"strings"
	"sync"
	"time"
)

// This client implements the published contract on its own. It must not import
// the simulator's codec: a shared codec would hide a shared mistake.

const sourceTimeLayout = "2006-01-02T15:04:05.0000000Z"

type envelope struct {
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

type outcome struct {
	Result         string  `json:"result"`
	Detail         string  `json:"detail"`
	OriginalResult *string `json:"originalResult"`
}

type client struct {
	contract   contract
	channel    string
	connection net.Conn
	reader     *bufio.Reader
	statements chan envelope
	responses  chan envelope
	heartbeats chan uint64
	ended      chan struct{}
	endCode    string // written once before ended closes
	writeMu    sync.Mutex
	stopBeat   chan struct{}
	stopOnce   sync.Once
}

func encode(contract contract, channel, kind, messageID string, body any) ([]byte, error) {
	payload, err := json.Marshal(body)
	if err != nil {
		return nil, err
	}
	digest := sha256.Sum256(payload)
	content, err := json.Marshal(envelope{
		ContractVersion: contract.ContractVersion, Channel: channel, MessageKind: kind, MessageID: messageID,
		SourceTime: time.Now().UTC().Format(sourceTimeLayout), PayloadHash: hex.EncodeToString(digest[:]), Body: payload,
	})
	if err != nil {
		return nil, err
	}
	return frame(content), nil
}

func frame(content []byte) []byte {
	return append(binary.BigEndian.AppendUint32(nil, uint32(len(content))), content...)
}

// readFrame returns a contract failure code, or an error for a dead transport.
func readFrame(reader io.Reader, contract contract, channel string) (envelope, string, error) {
	var prefix [4]byte
	if _, err := io.ReadFull(reader, prefix[:]); err != nil {
		return envelope{}, "", err
	}
	length := binary.BigEndian.Uint32(prefix[:])
	if length == 0 || length > contract.Frame.MaximumBodyBytes {
		return envelope{}, "frame_bound", nil
	}
	content := make([]byte, length)
	if _, err := io.ReadFull(reader, content); err != nil {
		return envelope{}, "", err
	}
	if code := checkObject(content, envelopeProperties); code != "" {
		return envelope{}, code, nil
	}
	var received envelope
	if err := json.Unmarshal(content, &received); err != nil {
		return envelope{}, "malformed_json", nil
	}
	digest := sha256.Sum256(received.Body)
	switch {
	case received.ContractVersion != contract.ContractVersion:
		return envelope{}, "unsupported_version", nil
	case received.Channel != channel:
		return envelope{}, "wrong_channel", nil
	case !slices.Contains(contract.Channels[channel].PeerKinds, received.MessageKind):
		return envelope{}, "unknown_kind", nil
	case hex.EncodeToString(digest[:]) != received.PayloadHash:
		return envelope{}, "payload_hash_mismatch", nil
	}
	return received, checkObject(received.Body, bodyProperties[received.MessageKind]), nil
}

type valueCheck func(json.RawMessage) bool

var envelopeProperties = map[string]valueCheck{
	"contractVersion": isText, "channel": isText, "messageKind": isText, "messageId": isText,
	"inResponseTo": orNull(isText), "peerEpoch": isCount, "sourceSequence": isCount,
	"sourceTime": isSourceTime, "payloadHash": isText, "body": isPresent,
}

var bodyProperties = map[string]map[string]valueCheck{
	"Challenge":     {"peerNonce": isText, "peerProof": isText},
	"Authenticated": {"sessionId": isText, "heartbeatIntervalMs": isPositive, "heartbeatTimeoutMs": isPositive},
	"Heartbeat":     {},
	"ControlStatement": {
		"statementId": isText, "statementKind": isText, "sourceAuthority": isText,
		"handlingCaseId": isText, "transitId": isText, "evidenceVersion": isPositive,
		"actionTime": isSourceTime, "validFrom": isSourceTime, "validUntil": orNull(isSourceTime),
		"cancelsStatementId": orNull(isText),
	},
	"HistoryUnavailable": {"detail": isText},
	"RequestOutcome":     {"result": isText, "detail": isText, "originalResult": orNull(isText)},
	"ProtocolError":      {"code": isText},
}

func isPresent(value json.RawMessage) bool { return !isNull(value) }

func isNull(value json.RawMessage) bool { return string(value) == "null" }

func isText(value json.RawMessage) bool {
	var text string
	return !isNull(value) && json.Unmarshal(value, &text) == nil && text != ""
}

func isCount(value json.RawMessage) bool {
	var count uint64
	return !isNull(value) && json.Unmarshal(value, &count) == nil
}

func isPositive(value json.RawMessage) bool { return isCount(value) && string(value) != "0" }

func isSourceTime(value json.RawMessage) bool {
	var text string
	if json.Unmarshal(value, &text) != nil {
		return false
	}
	parsed, err := time.Parse(sourceTimeLayout, text)
	return err == nil && parsed.Format(sourceTimeLayout) == text
}

func orNull(check valueCheck) valueCheck {
	return func(value json.RawMessage) bool { return isNull(value) || check(value) }
}

// checkObject requires one flat object with each expected property once and a
// valid value. Decoding into a struct would hide missing, repeated, extra, and
// null properties.
func checkObject(content []byte, expected map[string]valueCheck) string {
	decoder := json.NewDecoder(bytes.NewReader(content))
	if opening, err := decoder.Token(); err != nil || opening != json.Delim('{') {
		return "malformed_json"
	}
	seen := make(map[string]json.RawMessage)
	for decoder.More() {
		token, err := decoder.Token()
		if err != nil {
			return "malformed_json"
		}
		var value json.RawMessage
		if err := decoder.Decode(&value); err != nil {
			return "malformed_json"
		}
		name := fmt.Sprint(token)
		_, repeated := seen[name]
		if _, known := expected[name]; repeated || !known {
			return "property_set_mismatch"
		}
		seen[name] = value
	}
	if _, err := decoder.Token(); err != nil {
		return "malformed_json"
	}
	if _, err := decoder.Token(); !errors.Is(err, io.EOF) {
		return "malformed_json"
	}
	if len(seen) != len(expected) {
		return "property_set_mismatch"
	}
	for name, value := range seen {
		if !expected[name](value) {
			return "invalid_field"
		}
	}
	return ""
}

func proof(key []byte, contract contract, role, channel, consumerNonce, peerNonce string) string {
	mac := hmac.New(sha256.New, key)
	mac.Write([]byte(strings.Join([]string{
		contract.ContractVersion, role, channel, contract.Authentication.Principal, consumerNonce, peerNonce}, "\n")))
	return hex.EncodeToString(mac.Sum(nil))
}

// dial authenticates one channel. A refusal by the peer returns its code.
func dial(contract contract, channel, address string, key []byte) (*client, string, error) {
	connection, err := net.DialTimeout("tcp", address, 2*time.Second)
	if err != nil {
		return nil, "", err
	}
	created := &client{
		contract: contract, channel: channel, connection: connection, reader: bufio.NewReader(connection),
		statements: make(chan envelope, 1024), responses: make(chan envelope, 64), heartbeats: make(chan uint64, 1024),
		ended: make(chan struct{}), stopBeat: make(chan struct{}),
	}
	code, err := created.authenticate(key)
	if err != nil || code != "" {
		return nil, code, errors.Join(err, connection.Close())
	}
	go created.receive()
	go created.beat()
	return created, "", nil
}

func (client *client) authenticate(key []byte) (string, error) {
	if err := client.connection.SetDeadline(time.Now().Add(client.contract.timeout())); err != nil {
		return "", err
	}
	nonce := randomID("")
	if err := client.send("Hello", "hello-"+nonce, map[string]any{
		"principal": client.contract.Authentication.Principal, "consumerNonce": nonce}); err != nil {
		return "", err
	}
	var challenge struct {
		PeerNonce string `json:"peerNonce"`
		PeerProof string `json:"peerProof"`
	}
	if code, err := client.handshakeReply("Challenge", &challenge); code != "" || err != nil {
		return code, err
	}
	// With the wrong key the peer's proof cannot match either. The probe still
	// answers so that the peer, not only the consumer, is seen refusing.
	peerTrusted := hmac.Equal([]byte(challenge.PeerProof), []byte(proof(key, client.contract, "peer", client.channel, nonce, challenge.PeerNonce)))
	if err := client.send("Authenticate", "authenticate-"+nonce, map[string]any{
		"consumerProof": proof(key, client.contract, "consumer", client.channel, nonce, challenge.PeerNonce)}); err != nil {
		return "", err
	}
	var authenticated struct {
		SessionID string `json:"sessionId"`
	}
	if code, err := client.handshakeReply("Authenticated", &authenticated); code != "" || err != nil {
		return code, err
	}
	if !peerTrusted {
		return "", errors.New("peer accepted this consumer without proving its own identity")
	}
	return "", client.connection.SetDeadline(time.Time{})
}

func (client *client) handshakeReply(kind string, body any) (string, error) {
	received, code, err := readFrame(client.reader, client.contract, client.channel)
	if err != nil {
		return "", fmt.Errorf("handshake reply: %w", err)
	}
	if code != "" {
		return "", fmt.Errorf("handshake reply rejected: %s", code)
	}
	if received.MessageKind == "ProtocolError" {
		return errorCode(received), nil
	}
	if received.MessageKind != kind {
		return "", fmt.Errorf("handshake received %s, want %s", received.MessageKind, kind)
	}
	return "", json.Unmarshal(received.Body, body)
}

func errorCode(received envelope) string {
	var body struct {
		Code string `json:"code"`
	}
	if err := json.Unmarshal(received.Body, &body); err != nil || body.Code == "" {
		return "unreadable_protocol_error"
	}
	return body.Code
}

func (client *client) receive() {
	defer close(client.ended)
	for {
		if err := client.connection.SetReadDeadline(time.Now().Add(client.contract.timeout())); err != nil {
			client.endCode = "closed"
			return
		}
		received, code, err := readFrame(client.reader, client.contract, client.channel)
		if err != nil {
			client.endCode = "closed"
			var transport net.Error
			if errors.As(err, &transport) && transport.Timeout() {
				client.endCode = "peer_heartbeat_lost"
			}
			return
		}
		if code != "" {
			client.endCode = "rejected:" + code
			return
		}
		switch received.MessageKind {
		case "Heartbeat":
			select {
			case client.heartbeats <- received.SourceSequence:
			default: // nobody is waiting; the next heartbeat carries newer truth
			}
		case "ControlStatement":
			client.statements <- received
		case "ProtocolError":
			client.endCode = "peer:" + errorCode(received)
			return
		default:
			client.responses <- received
		}
	}
}

func (client *client) beat() {
	ticker := time.NewTicker(client.contract.interval())
	defer ticker.Stop()
	for {
		select {
		case <-client.stopBeat:
			return
		case <-client.ended:
			return
		case <-ticker.C:
			if err := client.send("Heartbeat", randomID("heartbeat-"), struct{}{}); err != nil {
				return // the reader reports why the channel ended
			}
		}
	}
}

func (client *client) stopHeartbeats() { client.stopOnce.Do(func() { close(client.stopBeat) }) }

func (client *client) send(kind, messageID string, body any) error {
	content, err := encode(client.contract, client.channel, kind, messageID, body)
	if err != nil {
		return err
	}
	return client.sendRaw(content)
}

func (client *client) sendRaw(content []byte) error {
	client.writeMu.Lock()
	defer client.writeMu.Unlock()
	_, err := client.connection.Write(content)
	return err
}

func (client *client) sendFragmented(content []byte) error {
	client.writeMu.Lock()
	defer client.writeMu.Unlock()
	for index := range content {
		if _, err := client.connection.Write(content[index : index+1]); err != nil {
			return err
		}
	}
	return nil
}

func (client *client) request(kind, messageID string, body any) (envelope, error) {
	if err := client.send(kind, messageID, body); err != nil {
		return envelope{}, err
	}
	select {
	case response := <-client.responses:
		if response.InResponseTo == nil || *response.InResponseTo != messageID {
			return envelope{}, fmt.Errorf("%s: response correlates with another request", kind)
		}
		return response, nil
	case <-client.ended:
		return envelope{}, fmt.Errorf("%s: channel ended: %s", kind, client.endCode)
	case <-time.After(stepTimeout):
		return envelope{}, fmt.Errorf("%s: no response", kind)
	}
}

// awaitHeartbeats discards buffered heartbeats first, so only liveness after
// this call counts.
func (client *client) awaitHeartbeats(count int) (uint64, error) {
	for len(client.heartbeats) > 0 {
		<-client.heartbeats
	}
	var latest uint64
	for range count {
		select {
		case latest = <-client.heartbeats:
		case <-client.ended:
			return 0, fmt.Errorf("%s channel ended: %s", client.channel, client.endCode)
		case <-time.After(stepTimeout):
			return 0, fmt.Errorf("%s channel has no heartbeat", client.channel)
		}
	}
	return latest, nil
}

func (client *client) awaitEnd() (string, error) {
	select {
	case <-client.ended:
		return client.endCode, nil
	case <-time.After(stepTimeout):
		return "", fmt.Errorf("%s channel stayed open", client.channel)
	}
}

func (client *client) close() error {
	client.stopHeartbeats()
	err := client.connection.Close()
	<-client.ended
	if errors.Is(err, net.ErrClosed) {
		return nil
	}
	return err
}

func randomID(prefix string) string {
	var value [16]byte
	if _, err := rand.Read(value[:]); err != nil {
		panic(fmt.Sprintf("operating system randomness is unavailable: %v", err))
	}
	return prefix + hex.EncodeToString(value[:])
}
