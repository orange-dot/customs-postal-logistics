package main

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"maps"
	"net/http"
	"slices"
	"time"
)

type step struct {
	Do           string         `json:"do"`
	Channel      string         `json:"channel"`
	Credential   string         `json:"credential"`
	FromSequence *uint64        `json:"fromSequence"`
	PeerEpoch    uint64         `json:"peerEpoch"`
	Action       map[string]any `json:"action"`
	Request      string         `json:"request"`
	MessageID    string         `json:"messageId"`
	Body         map[string]any `json:"body"`
	Variant      string         `json:"variant"`
	Count        int            `json:"count"`
	Steps        []step         `json:"steps"`
	Expect       string         `json:"expect"`
}

type event struct {
	Sequence    int          `json:"sequence"`
	Step        int          `json:"step"`
	Component   string       `json:"component"`
	Kind        string       `json:"kind"`
	Channel     string       `json:"channel,omitempty"`
	Detail      string       `json:"detail,omitempty"`
	StatementID string       `json:"statementId,omitempty"`
	Cancels     string       `json:"cancels,omitempty"`
	Transitions []transition `json:"transitions,omitempty"`
	// PeerRequirements is the peer's own state read after the event.
	PeerRequirements map[string]string `json:"peerRequirements"`
}

type projection struct {
	Requirements      map[string]string `json:"requirements"`
	Duplicates        int               `json:"duplicates"`
	IdentityConflicts int               `json:"identityConflicts"`
	SequenceGapOpen   bool              `json:"sequenceGapOpen"`
	Transfers         map[string]string `json:"transfers"`
	SessionsOpened    map[string]int    `json:"sessionsOpened"`
}

type caseResult struct {
	CaseID           string            `json:"caseId"`
	Status           string            `json:"status"`
	Error            string            `json:"error,omitempty"`
	Projection       projection        `json:"projection"`
	PeerRequirements map[string]string `json:"peerRequirements"`
	Timeline         []event           `json:"timeline"`
}

type peerState struct {
	SourceSequence uint64 `json:"sourceSequence"`
	Requirements   []struct {
		StatementID string `json:"statementId"`
		State       string `json:"state"`
	} `json:"requirements"`
	Transfers []struct {
		TransferID string `json:"transferId"`
		State      string `json:"state"`
	} `json:"transfers"`
	Channels map[string]struct {
		SessionsOpened int `json:"sessionsOpened"`
	} `json:"channels"`
}

func (state peerState) requirements() map[string]string {
	values := make(map[string]string, len(state.Requirements))
	for _, requirement := range state.Requirements {
		values[requirement.StatementID] = requirement.State
	}
	return values
}

type runner struct {
	contract   contract
	addresses  map[string]string
	simulation string
	key        []byte
	http       *http.Client
	clients    map[string]*client
	ledger     *ledger
	timeline   []event
	step       int
}

func newRunner(contract contract, addresses map[string]string, simulation string, key []byte) *runner {
	return &runner{
		contract: contract, addresses: addresses, simulation: simulation, key: key,
		http: &http.Client{Timeout: 5 * time.Second}, clients: make(map[string]*client), ledger: newLedger(),
	}
}

func (runner *runner) execute(selected scenarioCase) (caseResult, error) {
	err := runner.steps(selected.Steps)
	if err == nil {
		err = runner.settle()
	}
	state, stateErr := runner.state()
	err = errors.Join(err, stateErr)
	for _, name := range slices.Sorted(maps.Keys(runner.clients)) {
		err = errors.Join(err, runner.clients[name].close())
	}
	result := caseResult{
		CaseID: selected.CaseID, Status: "observed", Timeline: runner.timeline, PeerRequirements: state.requirements(),
		Projection: projection{
			Requirements: runner.ledger.requirements, Duplicates: runner.ledger.duplicates,
			IdentityConflicts: runner.ledger.identityConflicts,
			SequenceGapOpen:   runner.ledger.applied < max(runner.ledger.highestSeen, state.SourceSequence),
			Transfers:         make(map[string]string), SessionsOpened: make(map[string]int),
		},
	}
	for _, transfer := range state.Transfers {
		result.Projection.Transfers[transfer.TransferID] = transfer.State
	}
	for name, channel := range state.Channels {
		result.Projection.SessionsOpened[name] = channel.SessionsOpened
	}
	if err != nil {
		result.Status = "failed"
		result.Error = err.Error()
	}
	return result, err
}

func (runner *runner) steps(steps []step) error {
	for index, next := range steps {
		runner.step = index + 1
		if err := runner.perform(next); err != nil {
			return fmt.Errorf("step %d %s: %w", runner.step, next.Do, err)
		}
	}
	return nil
}

// settle folds in anything the peer sent that no step asked for, so an
// unexpected delivery changes the projection instead of being ignored.
func (runner *runner) settle() error {
	control, connected := runner.clients["control"]
	if !connected {
		return nil
	}
	runner.step++
	if _, err := control.awaitHeartbeats(2); err != nil {
		return err
	}
	for len(control.statements) > 0 {
		if err := runner.observe(<-control.statements); err != nil {
			return err
		}
	}
	return nil
}

func (runner *runner) perform(next step) error {
	switch next.Do {
	case "connect":
		return runner.connect(next)
	case "disconnect":
		connected, err := runner.client(next.Channel)
		if err != nil {
			return err
		}
		delete(runner.clients, next.Channel)
		if err := connected.close(); err != nil {
			return err
		}
		return runner.record(event{Component: "probe", Kind: "disconnected", Channel: next.Channel})
	case "peer_action":
		answer, err := runner.act(next.Action)
		if err != nil {
			return err
		}
		if err := expect(next.Expect, answer); err != nil {
			return err
		}
		return runner.record(event{Component: "peer", Kind: "action", Detail: fmt.Sprintf("%v: %s", next.Action["kind"], answer)})
	case "receive":
		return runner.receive(next.Count)
	case "request":
		answer, err := runner.request(next)
		if err != nil {
			return err
		}
		if err := expect(next.Expect, answer); err != nil {
			return err
		}
		return runner.record(event{Component: "peer", Kind: "RequestOutcome", Channel: next.Channel, Detail: next.Request + ": " + answer})
	case "await_heartbeats":
		connected, err := runner.client(next.Channel)
		if err != nil {
			return err
		}
		latest, err := connected.awaitHeartbeats(next.Count)
		if err != nil {
			return err
		}
		gap := "current"
		if next.Channel == "control" && latest > runner.ledger.highestSeen {
			gap = "undelivered_statement_known"
		}
		if err := expect(next.Expect, gap); err != nil {
			return err
		}
		return runner.record(event{Component: "peer", Kind: "Heartbeat", Channel: next.Channel, Detail: gap})
	case "stop_heartbeats":
		connected, err := runner.client(next.Channel)
		if err != nil {
			return err
		}
		connected.stopHeartbeats()
		return runner.record(event{Component: "probe", Kind: "heartbeats_stopped", Channel: next.Channel})
	case "send_raw":
		connected, err := runner.client(next.Channel)
		if err != nil {
			return err
		}
		content, err := runner.rawFrame(next)
		if err != nil {
			return err
		}
		if next.Variant == "single_byte_fragments" {
			err = connected.sendFragmented(content)
		} else {
			err = connected.sendRaw(content)
		}
		if err != nil {
			return err
		}
		return runner.record(event{Component: "probe", Kind: "raw_frame_sent", Channel: next.Channel, Detail: next.Variant})
	case "await_end":
		connected, err := runner.client(next.Channel)
		if err != nil {
			return err
		}
		code, err := connected.awaitEnd()
		if err != nil {
			return err
		}
		if err := expect(next.Expect, code); err != nil {
			return err
		}
		for len(connected.statements) > 0 {
			if err := runner.observe(<-connected.statements); err != nil {
				return err
			}
		}
		delete(runner.clients, next.Channel)
		if err := connected.close(); err != nil {
			return err
		}
		return runner.record(event{Component: "peer", Kind: "channel_ended", Channel: next.Channel, Detail: code})
	case "concurrently":
		return runner.concurrently(next)
	default:
		return errors.New("step is outside the scenario vocabulary")
	}
}

func (runner *runner) connect(next step) error {
	key := runner.key
	if next.Credential == "invalid" {
		key = append(slices.Clone(key), "-invalid"...)
	}
	connected, code, err := dial(runner.contract, next.Channel, runner.addresses[next.Channel], key)
	if err != nil {
		return err
	}
	answer := "connected"
	if code != "" {
		answer = code
	} else {
		if previous, found := runner.clients[next.Channel]; found {
			if err := previous.close(); err != nil {
				return err
			}
		}
		runner.clients[next.Channel] = connected
		if next.Channel == "control" {
			answer, err = runner.subscribe(connected, next)
			if err != nil {
				return err
			}
		}
	}
	if err := expect(next.Expect, answer); err != nil {
		return err
	}
	return runner.record(event{Component: "peer", Kind: "connection", Channel: next.Channel, Detail: answer})
}

func (runner *runner) subscribe(connected *client, next step) (string, error) {
	epoch := next.PeerEpoch
	if epoch == 0 {
		epoch = 1
	}
	from := runner.ledger.applied
	if next.FromSequence != nil {
		from = *next.FromSequence
	}
	response, err := connected.request("Subscribe", randomID("subscribe-"), map[string]any{"peerEpoch": epoch, "lastAppliedSequence": from})
	if err != nil {
		return "", err
	}
	if response.MessageKind == "HistoryUnavailable" {
		return "history_unavailable", nil
	}
	return "connected", nil
}

func (runner *runner) receive(count int) error {
	connected, err := runner.client("control")
	if err != nil {
		return err
	}
	for range count {
		select {
		case received := <-connected.statements:
			if err := runner.observe(received); err != nil {
				return err
			}
		case <-time.After(stepTimeout):
			return errors.New("statement was not delivered")
		}
	}
	return nil
}

func (runner *runner) observe(received envelope) error {
	body, transitions, err := runner.ledger.observe(runner.contract, received)
	if err != nil {
		return err
	}
	cancels := ""
	if body.CancelsStatementID != nil {
		cancels = *body.CancelsStatementID
	}
	return runner.record(event{
		Component: "peer", Kind: received.MessageKind, Channel: "control", Detail: body.StatementKind,
		StatementID: body.StatementID, Cancels: cancels, Transitions: transitions,
	})
}

func (runner *runner) request(next step) (string, error) {
	connected, err := runner.client(next.Channel)
	if err != nil {
		return "", err
	}
	response, err := connected.request(next.Request, next.MessageID, next.Body)
	if err != nil {
		return "", err
	}
	var answer outcome
	if err := json.Unmarshal(response.Body, &answer); err != nil {
		return "", err
	}
	return answer.Result + "/" + answer.Detail, nil
}

// concurrently starts every sub-step together. The answers form a multiset:
// which contender wins is timing, how many win is contract.
func (runner *runner) concurrently(next step) error {
	type answered struct {
		value string
		err   error
	}
	start := make(chan struct{})
	answers := make(chan answered, len(next.Steps))
	for _, contender := range next.Steps {
		go func() {
			<-start
			switch contender.Do {
			case "peer_action":
				value, err := runner.act(contender.Action)
				answers <- answered{value, err}
			case "request":
				value, err := runner.request(contender)
				answers <- answered{value, err}
			default:
				answers <- answered{"", fmt.Errorf("%s cannot run concurrently", contender.Do)}
			}
		}()
	}
	close(start)
	var observed, expected []string
	for _, contender := range next.Steps {
		answer := <-answers
		if answer.err != nil {
			return answer.err
		}
		observed = append(observed, answer.value)
		expected = append(expected, contender.Expect)
	}
	slices.Sort(observed)
	slices.Sort(expected)
	if !slices.Equal(observed, expected) {
		return fmt.Errorf("observed %v, want %v", observed, expected)
	}
	return runner.record(event{Component: "peer", Kind: "concurrent_answers", Detail: fmt.Sprint(observed)})
}

func (runner *runner) client(channel string) (*client, error) {
	connected, found := runner.clients[channel]
	if !found {
		return nil, fmt.Errorf("%s channel is not connected", channel)
	}
	return connected, nil
}

func (runner *runner) rawFrame(next step) ([]byte, error) {
	valid, err := encode(runner.contract, next.Channel, "Heartbeat", randomID("raw-"), struct{}{})
	if err != nil {
		return nil, err
	}
	body := valid[4:]
	switch next.Variant {
	case "single_byte_fragments":
		return valid, nil
	case "malformed_json":
		return frame(body[:len(body)/2]), nil
	case "unknown_kind":
		return frame(bytes.Replace(body, []byte(`"Heartbeat"`), []byte(`"UnreviewedConsumerKind"`), 1)), nil
	case "payload_hash_mismatch":
		return frame(bytes.Replace(body, []byte(`"body":{}`), []byte(`"body":{ }`), 1)), nil
	case "zero_length_frame":
		return frame(nil), nil
	case "oversize_frame":
		return binary.BigEndian.AppendUint32(nil, runner.contract.Frame.MaximumBodyBytes+1), nil
	case "wrong_channel":
		return frame(bytes.Replace(body, []byte(`"channel":"`+next.Channel+`"`), []byte(`"channel":"other"`), 1)), nil
	default:
		return nil, fmt.Errorf("unknown raw frame variant %q", next.Variant)
	}
}

// act returns "accepted" or the peer's refusal code.
func (runner *runner) act(action map[string]any) (string, error) {
	payload, err := json.Marshal(action)
	if err != nil {
		return "", err
	}
	response, err := runner.http.Post("http://"+runner.simulation+"/v1/actions", "application/json", bytes.NewReader(payload))
	if err != nil {
		return "", err
	}
	defer response.Body.Close()
	var answer struct {
		Status string `json:"status"`
		Error  string `json:"error"`
	}
	if err := json.NewDecoder(response.Body).Decode(&answer); err != nil {
		return "", err
	}
	switch response.StatusCode {
	case http.StatusOK:
		return answer.Status, nil
	case http.StatusUnprocessableEntity:
		return answer.Error, nil
	default:
		return "", fmt.Errorf("simulation control returned HTTP %d: %s", response.StatusCode, answer.Error)
	}
}

func (runner *runner) state() (peerState, error) {
	var state peerState
	response, err := runner.http.Get("http://" + runner.simulation + "/v1/state")
	if err != nil {
		return state, err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		body, readErr := io.ReadAll(response.Body)
		return state, errors.Join(fmt.Errorf("state returned HTTP %d: %s", response.StatusCode, body), readErr)
	}
	return state, json.NewDecoder(response.Body).Decode(&state)
}

func (runner *runner) record(observed event) error {
	state, err := runner.state()
	if err != nil {
		return err
	}
	observed.Sequence = len(runner.timeline) + 1
	observed.Step = runner.step
	observed.PeerRequirements = state.requirements()
	runner.timeline = append(runner.timeline, observed)
	return nil
}

func expect(expected, observed string) error {
	if expected != observed {
		return fmt.Errorf("observed %q, want %q", observed, expected)
	}
	return nil
}
