package independentpeer

import (
	"bufio"
	"context"
	"crypto/hmac"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"slices"
	"sync"
	"time"

	"customs-postal-logistics/simulator/internal/independentprotocol"
)

const (
	outboundCapacity   = 512
	minimumNonceLength = 32
)

// session is one authenticated connection of one channel. subscribed and
// closeReason are guarded by Peer.mu; the connection has one writer goroutine.
type session struct {
	channel     string
	connection  net.Conn
	outbound    chan []byte
	subscribed  bool
	closeReason string
}

// enqueue never blocks the peer. A consumer that stops reading loses its
// session, not the statement: history still holds it.
func (current *session) enqueue(frame []byte) {
	select {
	case current.outbound <- frame:
	default:
		current.closeFor("outbound_capacity")
	}
}

func (current *session) closeFor(reason string) {
	if current.closeReason == "" {
		current.closeReason = reason
	}
	_ = current.connection.Close()
}

// Serve accepts connections for one channel until ctx ends.
func (peer *Peer) Serve(ctx context.Context, channel string, listener net.Listener) error {
	stop := context.AfterFunc(ctx, func() { _ = listener.Close() })
	defer stop()
	var connections sync.WaitGroup
	defer connections.Wait()
	for {
		connection, err := listener.Accept()
		if err != nil {
			if ctx.Err() != nil {
				return nil
			}
			return err
		}
		connections.Go(func() {
			closeOnStop := context.AfterFunc(ctx, func() { _ = connection.Close() })
			defer closeOnStop()
			peer.serveConnection(channel, connection)
		})
	}
}

func (peer *Peer) serveConnection(channel string, connection net.Conn) {
	defer connection.Close()
	if peer.isRefused(channel) {
		return
	}
	reader := bufio.NewReader(connection)
	if err := peer.authenticate(channel, connection, reader); err != nil {
		log.Printf("channel=%s handshake closed: %v", channel, err)
		peer.sendProtocolError(channel, connection, err)
		return
	}

	current := &session{channel: channel, connection: connection, outbound: make(chan []byte, outboundCapacity)}
	if !peer.register(current) {
		return
	}
	done := make(chan struct{})
	var writer sync.WaitGroup
	writer.Go(func() { peer.write(current, done) })
	err := peer.read(current, reader)
	close(done)
	writer.Wait()
	reason := peer.unregister(current, err)
	log.Printf("channel=%s session closed: %s", channel, reason)
	peer.sendProtocolError(channel, connection, err)
}

func (peer *Peer) isRefused(channel string) bool {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	return peer.channels[channel].refused
}

// authenticate proves both ends know the per-run key for this channel. The
// consumer can therefore attribute statements to the configured peer.
func (peer *Peer) authenticate(channel string, connection net.Conn, reader io.Reader) error {
	if err := connection.SetDeadline(time.Now().Add(peer.config.HeartbeatTimeout)); err != nil {
		return err
	}
	helloEnvelope, err := expectKind(reader, channel, independentprotocol.KindHello)
	if err != nil {
		return err
	}
	hello, err := independentprotocol.DecodeBody[independentprotocol.Hello](helloEnvelope)
	if err != nil {
		return err
	}
	if hello.Principal != peer.config.Principal || len(hello.ConsumerNonce) < minimumNonceLength {
		return &independentprotocol.Error{Code: "authentication_failed", Detail: "principal or nonce"}
	}
	peerNonce := randomHex()
	proof := func(role string) string {
		return independentprotocol.Proof(peer.config.Key, role, channel, hello.Principal, hello.ConsumerNonce, peerNonce)
	}
	if err := peer.writeUnowned(connection, channel, independentprotocol.KindChallenge, &helloEnvelope.MessageID,
		independentprotocol.Challenge{PeerNonce: peerNonce, PeerProof: proof("peer")}); err != nil {
		return err
	}
	answerEnvelope, err := expectKind(reader, channel, independentprotocol.KindAuthenticate)
	if err != nil {
		return err
	}
	answer, err := independentprotocol.DecodeBody[independentprotocol.Authenticate](answerEnvelope)
	if err != nil {
		return err
	}
	if !hmac.Equal([]byte(answer.ConsumerProof), []byte(proof("consumer"))) {
		return &independentprotocol.Error{Code: "authentication_failed", Detail: "consumer proof"}
	}
	return peer.writeUnowned(connection, channel, independentprotocol.KindAuthenticated, &answerEnvelope.MessageID,
		independentprotocol.Authenticated{
			SessionID:           randomHex(),
			HeartbeatIntervalMs: peer.config.HeartbeatInterval.Milliseconds(),
			HeartbeatTimeoutMs:  peer.config.HeartbeatTimeout.Milliseconds(),
		})
}

func expectKind(reader io.Reader, channel, kind string) (independentprotocol.Envelope, error) {
	envelope, err := readChannelFrame(reader, channel)
	if err != nil {
		return independentprotocol.Envelope{}, err
	}
	if envelope.MessageKind != kind {
		return independentprotocol.Envelope{}, &independentprotocol.Error{
			Code: "authentication_failed", Detail: envelope.MessageKind + " before authentication"}
	}
	return envelope, nil
}

func readChannelFrame(reader io.Reader, channel string) (independentprotocol.Envelope, error) {
	envelope, err := independentprotocol.ReadFrame(reader)
	if err != nil {
		return independentprotocol.Envelope{}, err
	}
	if envelope.Channel != channel {
		return independentprotocol.Envelope{}, &independentprotocol.Error{Code: "wrong_channel", Detail: envelope.Channel}
	}
	if !slices.Contains(independentprotocol.ConsumerKinds[channel], envelope.MessageKind) {
		return independentprotocol.Envelope{}, &independentprotocol.Error{Code: "kind_not_allowed", Detail: envelope.MessageKind}
	}
	return envelope, nil
}

// register makes this the channel's session. The newest authenticated session
// wins, so a half-open connection cannot block a reconnect.
func (peer *Peer) register(current *session) bool {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	channel := peer.channels[current.channel]
	if channel.refused {
		return false
	}
	if channel.current != nil {
		channel.current.closeFor("superseded")
	}
	channel.current = current
	channel.opened++
	return true
}

func (peer *Peer) unregister(current *session, err error) string {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	reason := current.closeReason
	if reason == "" {
		reason = closeReason(err)
	}
	peer.transfers.interrupt(current)
	channel := peer.channels[current.channel]
	if channel.current == current {
		channel.current = nil
		channel.lastCloseReason = reason
	}
	return reason
}

func (peer *Peer) read(current *session, reader io.Reader) error {
	for {
		if err := current.connection.SetReadDeadline(time.Now().Add(peer.config.HeartbeatTimeout)); err != nil {
			return err
		}
		envelope, err := readChannelFrame(reader, current.channel)
		if err != nil {
			return err
		}
		if envelope.MessageKind == independentprotocol.KindHeartbeat {
			continue
		}
		if err := peer.handle(current, envelope); err != nil {
			return err
		}
	}
}

// write drains queued frames before each heartbeat. A consumer that sees a
// heartbeat has therefore already been sent everything queued before it.
func (peer *Peer) write(current *session, done <-chan struct{}) {
	ticker := time.NewTicker(peer.config.HeartbeatInterval)
	defer ticker.Stop()
	for {
		select {
		case <-done:
			return
		case frame := <-current.outbound:
			if !peer.writeFrame(current, frame) {
				return
			}
			continue
		case <-ticker.C:
		}
		frame, silenced := peer.heartbeat(current)
		for len(current.outbound) > 0 {
			if !peer.writeFrame(current, <-current.outbound) {
				return
			}
		}
		if !silenced && !peer.writeFrame(current, frame) {
			return
		}
	}
}

func (peer *Peer) writeFrame(current *session, frame []byte) bool {
	err := current.connection.SetWriteDeadline(time.Now().Add(peer.config.HeartbeatTimeout))
	if err == nil {
		_, err = current.connection.Write(frame)
	}
	if err != nil {
		peer.mu.Lock()
		defer peer.mu.Unlock()
		current.closeFor("write_failed")
		return false
	}
	return true
}

func (peer *Peer) heartbeat(current *session) ([]byte, bool) {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	if peer.channels[current.channel].heartbeatSilenced {
		return nil, true
	}
	envelope, err := independentprotocol.NewEnvelope(
		current.channel, independentprotocol.KindHeartbeat, "heartbeat-"+randomHex(), nil,
		peer.config.PeerEpoch, peer.authority.sequence(), peer.now(), independentprotocol.Empty{})
	if err != nil {
		current.closeFor("heartbeat_encoding_failed")
		return nil, true
	}
	frame, err := independentprotocol.EncodeFrame(envelope)
	if err != nil {
		current.closeFor("heartbeat_encoding_failed")
		return nil, true
	}
	return frame, false
}

// writeUnowned writes one frame while no writer goroutine owns the connection.
func (peer *Peer) writeUnowned(connection net.Conn, channel, kind string, inResponseTo *string, body any) error {
	envelope, err := independentprotocol.NewEnvelope(
		channel, kind, kind+"-"+randomHex(), inResponseTo, peer.config.PeerEpoch, 0, peer.now(), body)
	if err != nil {
		return err
	}
	frame, err := independentprotocol.EncodeFrame(envelope)
	if err != nil {
		return err
	}
	if err := connection.SetWriteDeadline(time.Now().Add(peer.config.HeartbeatTimeout)); err != nil {
		return err
	}
	_, err = connection.Write(frame)
	return err
}

// sendProtocolError names a contract failure before the connection closes. A
// peer that is already gone cannot be told, so that failure is only logged.
func (peer *Peer) sendProtocolError(channel string, connection net.Conn, cause error) {
	code := protocolCode(cause)
	if code == "" {
		return
	}
	if err := peer.writeUnowned(connection, channel, independentprotocol.KindProtocolError, nil,
		independentprotocol.ProtocolError{Code: code}); err != nil {
		log.Printf("channel=%s protocol error %s was not delivered: %v", channel, code, err)
		return
	}
	drainAfterError(connection, peer.config.HeartbeatTimeout)
}

// drainAfterError half-closes and discards unread input. Closing with unread
// bytes would reset the connection and could destroy the error in flight.
func drainAfterError(connection net.Conn, timeout time.Duration) {
	half, ok := connection.(*net.TCPConn)
	if !ok {
		return
	}
	if err := errors.Join(half.CloseWrite(), half.SetReadDeadline(time.Now().Add(timeout))); err != nil {
		return
	}
	if _, err := io.Copy(io.Discard, half); err != nil {
		log.Printf("connection ended before the consumer closed it: %v", err)
	}
}

func protocolCode(err error) string {
	var failure *independentprotocol.Error
	if errors.As(err, &failure) {
		return failure.Code
	}
	var transport net.Error
	if errors.As(err, &transport) && transport.Timeout() {
		return "heartbeat_timeout"
	}
	return ""
}

func closeReason(err error) string {
	if code := protocolCode(err); code != "" {
		return code
	}
	if errors.Is(err, io.EOF) {
		return "consumer_closed"
	}
	return "connection_lost"
}

func randomHex() string {
	var value [minimumNonceLength / 2]byte
	if _, err := rand.Read(value[:]); err != nil {
		panic(fmt.Sprintf("operating system randomness is unavailable: %v", err))
	}
	return hex.EncodeToString(value[:])
}
