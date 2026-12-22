package independentpeer

import (
	"errors"
	"fmt"
	"math/rand/v2"
	"testing"

	"customs-postal-logistics/simulator/internal/independentprotocol"
)

const testAuthority = "synthetic-independent-authority"

func TestCancellationClosesOnlyItsRequirement(t *testing.T) {
	peer := testPeer()
	mustIssue(t, peer, intercept("intercept-1", "case-1"))
	mustIssue(t, peer, intercept("intercept-2", "case-1"))
	mustIssue(t, peer, cancellation("cancel-1", "case-1", "intercept-1"))
	assertStates(t, peer, map[string]string{"intercept-1": stateCancelled, "intercept-2": stateActive})
	mustIssue(t, peer, intercept("intercept-3", "case-1"))
	assertStates(t, peer, map[string]string{"intercept-1": stateCancelled, "intercept-2": stateActive, "intercept-3": stateActive})
}

func TestRefusedStatementsLeaveHistoryUnchanged(t *testing.T) {
	foreign := cancellation("cancel-1", "case-1", "intercept-1")
	foreign.SourceAuthority = "synthetic-other-authority"
	changed := intercept("intercept-1", "case-1")
	changed.EvidenceVersion = 2
	reusedAsCancellation := cancellation("intercept-1", "case-1", "intercept-1")
	unknownKind := intercept("intercept-9", "case-1")
	unknownKind.StatementKind = "ReleaseAuthorised"
	for name, test := range map[string]struct {
		request StatementRequest
		err     error
	}{
		"foreign authority":        {foreign, ErrForeignAuthority},
		"unknown requirement":      {cancellation("cancel-1", "case-1", "intercept-9"), ErrUnknownRequirement},
		"another subject":          {cancellation("cancel-1", "case-2", "intercept-1"), ErrSubjectMismatch},
		"changed content":          {changed, ErrIdentityConflict},
		"identity as cancellation": {reusedAsCancellation, ErrIdentityConflict},
		"release kind":             {unknownKind, ErrInvalidStatement},
	} {
		t.Run(name, func(t *testing.T) {
			peer := testPeer()
			mustIssue(t, peer, intercept("intercept-1", "case-1"))
			if err := peer.Issue(test.request); !errors.Is(err, test.err) {
				t.Fatalf("error=%v, want %v", err, test.err)
			}
			if peer.State().SourceSequence != 1 {
				t.Fatal("refused statement entered history")
			}
			assertStates(t, peer, map[string]string{"intercept-1": stateActive})
		})
	}
}

func TestIdenticalReissueIsIdempotentAndCancellationIsSingle(t *testing.T) {
	peer := testPeer()
	mustIssue(t, peer, intercept("intercept-1", "case-1"))
	mustIssue(t, peer, intercept("intercept-1", "case-1"))
	mustIssue(t, peer, cancellation("cancel-1", "case-1", "intercept-1"))
	mustIssue(t, peer, cancellation("cancel-1", "case-1", "intercept-1"))
	if err := peer.Issue(cancellation("cancel-2", "case-1", "intercept-1")); !errors.Is(err, ErrAlreadyCancelled) {
		t.Fatalf("second cancellation: %v", err)
	}
	if sequence := peer.State().SourceSequence; sequence != 2 {
		t.Fatalf("sequence=%d, want 2", sequence)
	}
}

func TestHistoryCapacityRefusesInsteadOfForgetting(t *testing.T) {
	peer := testPeer()
	for index := range historyCapacity {
		mustIssue(t, peer, intercept(fmt.Sprintf("intercept-%d", index), "case-1"))
	}
	if err := peer.Issue(intercept("one-more", "case-1")); !errors.Is(err, ErrHistoryCapacity) {
		t.Fatalf("error=%v", err)
	}
	if peer.State().Requirements[0].StatementID != "intercept-0" {
		t.Fatal("oldest requirement was forgotten")
	}
}

// TestOnlyAnAcceptedCancellationClosesARequirement drives random interleavings
// of every input the peer has and compares requirement state with a model that
// knows only accepted requirements and cancellations.
func TestOnlyAnAcceptedCancellationClosesARequirement(t *testing.T) {
	for seed := range uint64(60) {
		random := rand.New(rand.NewPCG(seed, 17))
		peer := testPeer()
		control := testSession(independentprotocol.ChannelControl)
		data := testSession(independentprotocol.ChannelData)
		model := make(map[string]string)
		for step := range 120 {
			target := fmt.Sprintf("intercept-%d", random.IntN(8))
			switch random.IntN(9) {
			case 0:
				if peer.Issue(intercept(target, "case-1")) == nil && model[target] == "" {
					model[target] = stateActive
				}
			case 1:
				if random.IntN(3) == 0 && peer.Issue(cancellation(fmt.Sprintf("cancel-%d", step), "case-1", target)) == nil {
					model[target] = stateCancelled
				}
			case 2:
				request(t, peer, control, independentprotocol.KindStatementReceipt, step, independentprotocol.StatementReceipt{StatementID: target})
			case 3:
				request(t, peer, data, independentprotocol.KindTransferStart, step, independentprotocol.TransferStart{TransferID: target, DeclaredItems: 1})
			case 4:
				request(t, peer, data, independentprotocol.KindItemSnapshot, step, independentprotocol.ItemSnapshot{
					TransferID: target, HandlingCaseID: "case-1", TransitID: "transit-1", SnapshotRevision: 1, EvidenceState: independentprotocol.EvidenceAbsent})
			case 5:
				request(t, peer, data, independentprotocol.KindTransferStop, step, independentprotocol.TransferStop{TransferID: target})
			case 6:
				if _, silenced := peer.heartbeat(control); silenced {
					t.Fatal("heartbeat was not produced")
				}
			case 7:
				if err := peer.Redeliver(target); err != nil && !errors.Is(err, ErrUnknownStatement) {
					t.Fatal(err)
				}
			case 8:
				if err := peer.EmitIdentityReuse(target); err != nil && !errors.Is(err, ErrUnknownStatement) {
					t.Fatal(err)
				}
			}
			assertStates(t, peer, model)
		}
	}
}

func testPeer() *Peer {
	return New(Config{SourceAuthority: testAuthority, Principal: "test-consumer", Key: []byte("unit-test-key"), PeerEpoch: 1})
}

func testSession(channel string) *session {
	return &session{channel: channel, outbound: make(chan []byte, outboundCapacity)}
}

func intercept(id, handlingCase string) StatementRequest {
	return StatementRequest{
		StatementID: id, StatementKind: independentprotocol.StatementIntercept, SourceAuthority: testAuthority,
		HandlingCaseID: handlingCase, TransitID: "transit-1", EvidenceVersion: 1,
	}
}

func cancellation(id, handlingCase, target string) StatementRequest {
	request := intercept(id, handlingCase)
	request.StatementKind = independentprotocol.StatementCancellation
	request.CancelsStatementID = target
	return request
}

func mustIssue(t *testing.T, peer *Peer, statement StatementRequest) {
	t.Helper()
	if err := peer.Issue(statement); err != nil {
		t.Fatal(err)
	}
}

func request(t *testing.T, peer *Peer, current *session, kind string, step int, body any) independentprotocol.RequestOutcome {
	t.Helper()
	envelope, err := independentprotocol.NewEnvelope(current.channel, kind, fmt.Sprintf("%s-%d", kind, step), nil, 0, 0, peer.now(), body)
	if err != nil {
		t.Fatal(err)
	}
	if err := peer.handle(current, envelope); err != nil {
		t.Fatal(err)
	}
	return readOutcome(t, current)
}

func assertStates(t *testing.T, peer *Peer, expected map[string]string) {
	t.Helper()
	requirements := peer.State().Requirements
	if len(requirements) != len(expected) {
		t.Fatalf("requirements=%+v, want %v", requirements, expected)
	}
	for _, view := range requirements {
		if expected[view.StatementID] != view.State {
			t.Fatalf("%s is %s, want %s", view.StatementID, view.State, expected[view.StatementID])
		}
	}
}
