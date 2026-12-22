package independentpeer

import (
	"encoding/binary"
	"slices"
	"strings"
	"sync"
	"time"

	"customs-postal-logistics/simulator/internal/independentprotocol"
)

// Config carries the reviewed profile values and the per-run key.
type Config struct {
	SourceAuthority   string
	Principal         string
	Key               []byte
	PeerEpoch         uint64
	HeartbeatInterval time.Duration
	HeartbeatTimeout  time.Duration
}

type ChannelView struct {
	Connected       bool   `json:"connected"`
	SessionsOpened  int    `json:"sessionsOpened"`
	LastCloseReason string `json:"lastCloseReason"`
}

type State struct {
	PeerEpoch      uint64                 `json:"peerEpoch"`
	SourceSequence uint64                 `json:"sourceSequence"`
	HeldDeliveries int                    `json:"heldDeliveries"`
	Requirements   []RequirementView      `json:"requirements"`
	Transfers      []TransferView         `json:"transfers"`
	Channels       map[string]ChannelView `json:"channels"`
}

type channelState struct {
	current           *session
	opened            int
	lastCloseReason   string
	refused           bool
	heartbeatSilenced bool
	requests          requestLedger
}

// Peer owns all simulator state behind one mutex. Channels share only the
// process; no channel event touches the other channel's state.
type Peer struct {
	config    Config
	now       func() time.Time
	mu        sync.Mutex
	authority *authority
	transfers transfers
	channels  map[string]*channelState
	holding   bool
	held      [][]byte
	corrupt   string
}

func New(config Config) *Peer {
	return &Peer{
		config: config, now: time.Now,
		authority: newAuthority(config.SourceAuthority, config.PeerEpoch),
		channels: map[string]*channelState{
			independentprotocol.ChannelControl: {requests: make(requestLedger)},
			independentprotocol.ChannelData:    {requests: make(requestLedger)},
		},
	}
}

func (peer *Peer) State() State {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	channels := make(map[string]ChannelView, len(peer.channels))
	for name, channel := range peer.channels {
		channels[name] = ChannelView{Connected: channel.current != nil, SessionsOpened: channel.opened, LastCloseReason: channel.lastCloseReason}
	}
	return State{
		PeerEpoch: peer.config.PeerEpoch, SourceSequence: peer.authority.sequence(), HeldDeliveries: len(peer.held),
		Requirements: peer.authority.views(), Transfers: peer.transfers.views(), Channels: channels,
	}
}

// Issue commits a statement to history before any delivery is attempted, so a
// lost channel can delay a restriction but cannot lose it.
func (peer *Peer) Issue(request StatementRequest) error {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	issued, err := peer.authority.issue(request, peer.now())
	if err != nil || issued == nil {
		return err
	}
	if peer.holding {
		peer.held = append(peer.held, issued.frame)
		return nil
	}
	peer.deliver(issued.frame)
	return nil
}

// Hold delays statement delivery until Release.
func (peer *Peer) Hold() {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	peer.holding = true
}

func (peer *Peer) Release(order string) error {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	switch order {
	case "forward":
	case "reverse":
		slices.Reverse(peer.held)
	default:
		return ErrUnknownDeliveryOrder
	}
	for _, frame := range peer.held {
		peer.deliver(frame)
	}
	peer.held = nil
	peer.holding = false
	return nil
}

// Redeliver sends the byte-identical frame again.
func (peer *Peer) Redeliver(statementID string) error {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	issued, err := peer.authority.statement(statementID)
	if err != nil {
		return err
	}
	peer.deliver(issued.frame)
	return nil
}

// EmitIdentityReuse sends a faulty cancellation carrying an existing
// requirement's identity. It never enters history.
func (peer *Peer) EmitIdentityReuse(statementID string) error {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	issued, err := peer.authority.statement(statementID)
	if err != nil {
		return err
	}
	now := peer.now()
	at := now.UTC().Format(independentprotocol.SourceTimeLayout)
	envelope, err := independentprotocol.NewEnvelope(
		independentprotocol.ChannelControl, independentprotocol.KindControlStatement, statementID, nil,
		peer.config.PeerEpoch, issued.sequence, now,
		independentprotocol.Statement{
			StatementID: statementID, StatementKind: independentprotocol.StatementCancellation,
			SourceAuthority: issued.request.SourceAuthority, HandlingCaseID: issued.request.HandlingCaseID,
			TransitID: issued.request.TransitID, EvidenceVersion: issued.request.EvidenceVersion,
			ActionTime: at, ValidFrom: at, CancelsStatementID: &statementID,
		})
	if err != nil {
		return err
	}
	frame, err := independentprotocol.EncodeFrame(envelope)
	if err != nil {
		return err
	}
	peer.deliver(frame)
	return nil
}

// CorruptNext damages the next statement delivery only; history stays intact.
func (peer *Peer) CorruptNext(variant string) error {
	switch variant {
	case "malformed_json", "unknown_kind", "payload_hash_mismatch":
	default:
		return ErrUnknownFault
	}
	peer.mu.Lock()
	defer peer.mu.Unlock()
	peer.corrupt = variant
	return nil
}

func (peer *Peer) RejectNextTransfer() {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	peer.transfers.rejectNext = true
}

// DropChannel closes one channel and refuses it until RestoreChannel.
func (peer *Peer) DropChannel(name string) error {
	return peer.withChannel(name, func(channel *channelState) {
		channel.refused = true
		if channel.current != nil {
			channel.current.closeFor("channel_dropped")
		}
	})
}

func (peer *Peer) RestoreChannel(name string) error {
	return peer.withChannel(name, func(channel *channelState) { channel.refused = false })
}

func (peer *Peer) SilenceHeartbeat(name string, silenced bool) error {
	return peer.withChannel(name, func(channel *channelState) { channel.heartbeatSilenced = silenced })
}

func (peer *Peer) withChannel(name string, change func(*channelState)) error {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	channel, found := peer.channels[name]
	if !found {
		return ErrUnknownChannel
	}
	change(channel)
	return nil
}

// deliver queues a statement frame for a subscribed control session. Without
// one the statement simply waits in history for the next subscription.
func (peer *Peer) deliver(frame []byte) {
	current := peer.channels[independentprotocol.ChannelControl].current
	if current == nil || !current.subscribed {
		return
	}
	if peer.corrupt != "" {
		frame = corruptFrame(frame, peer.corrupt)
		peer.corrupt = ""
	}
	current.enqueue(frame)
}

func corruptFrame(frame []byte, variant string) []byte {
	body := string(frame[4:])
	switch variant {
	case "malformed_json":
		body = body[:len(body)/2]
	case "unknown_kind":
		body = strings.Replace(body, `"messageKind":"ControlStatement"`, `"messageKind":"UnreviewedControlKind"`, 1)
	case "payload_hash_mismatch":
		body = strings.Replace(body, `"evidenceVersion":`, `"evidenceVersion":9`, 1)
	}
	return append(binary.BigEndian.AppendUint32(nil, uint32(len(body))), body...)
}

// handle processes one authenticated non-heartbeat request and queues its
// response on the same session.
func (peer *Peer) handle(current *session, envelope independentprotocol.Envelope) error {
	peer.mu.Lock()
	defer peer.mu.Unlock()
	if envelope.MessageKind == independentprotocol.KindSubscribe {
		return peer.subscribe(current, envelope)
	}

	var apply func() (string, string)
	switch envelope.MessageKind {
	case independentprotocol.KindStatementReceipt:
		body, err := independentprotocol.DecodeBody[independentprotocol.StatementReceipt](envelope)
		if err != nil {
			return err
		}
		apply = func() (string, string) {
			if err := peer.authority.receive(body.StatementID); err != nil {
				return independentprotocol.ResultRejected, err.Error()
			}
			return independentprotocol.ResultRecorded, "receipt_recorded"
		}
	case independentprotocol.KindTransferStart:
		body, err := independentprotocol.DecodeBody[independentprotocol.TransferStart](envelope)
		if err != nil {
			return err
		}
		apply = func() (string, string) { return peer.transfers.start(current, body) }
	case independentprotocol.KindItemSnapshot:
		body, err := independentprotocol.DecodeBody[independentprotocol.ItemSnapshot](envelope)
		if err != nil {
			return err
		}
		apply = func() (string, string) { return peer.transfers.snapshot(body) }
	case independentprotocol.KindTransferStop:
		body, err := independentprotocol.DecodeBody[independentprotocol.TransferStop](envelope)
		if err != nil {
			return err
		}
		apply = func() (string, string) { return peer.transfers.stop(body) }
	default:
		return &independentprotocol.Error{Code: "kind_not_allowed", Detail: envelope.MessageKind}
	}
	outcome := peer.channels[current.channel].requests.apply(envelope, apply)
	return peer.respond(current, independentprotocol.KindRequestOutcome, envelope.MessageID, outcome)
}

// subscribe replays history and enables live delivery under one lock, so no
// statement can fall between the replay and the live stream.
func (peer *Peer) subscribe(current *session, envelope independentprotocol.Envelope) error {
	body, err := independentprotocol.DecodeBody[independentprotocol.Subscribe](envelope)
	if err != nil {
		return err
	}
	unavailable := ""
	switch {
	case body.PeerEpoch != peer.config.PeerEpoch:
		unavailable = "peer_epoch_mismatch"
	case body.LastAppliedSequence > peer.authority.sequence():
		unavailable = "sequence_ahead_of_history"
	}
	if unavailable != "" {
		return peer.respond(current, independentprotocol.KindHistoryUnavailable, envelope.MessageID,
			independentprotocol.HistoryUnavailable{Detail: unavailable})
	}
	if err := peer.respond(current, independentprotocol.KindRequestOutcome, envelope.MessageID,
		independentprotocol.RequestOutcome{Result: independentprotocol.ResultRecorded, Detail: "subscribed"}); err != nil {
		return err
	}
	current.subscribed = true
	for _, issued := range peer.authority.after(body.LastAppliedSequence) {
		peer.deliver(issued.frame)
	}
	return nil
}

func (peer *Peer) respond(current *session, kind, requestID string, body any) error {
	envelope, err := independentprotocol.NewEnvelope(
		current.channel, kind, "response-"+requestID, &requestID,
		peer.config.PeerEpoch, peer.authority.sequence(), peer.now(), body)
	if err != nil {
		return err
	}
	frame, err := independentprotocol.EncodeFrame(envelope)
	if err != nil {
		return err
	}
	current.enqueue(frame)
	return nil
}
