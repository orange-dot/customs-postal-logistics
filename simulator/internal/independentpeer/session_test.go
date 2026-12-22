package independentpeer

import (
	"bytes"
	"context"
	"fmt"
	"io"
	"net"
	"sync"
	"testing"
	"time"

	"customs-postal-logistics/simulator/internal/independentprotocol"
)

func TestRequestIdentityIsIdempotentAndConflictsAreExplicit(t *testing.T) {
	peer := testPeer()
	data := testSession(independentprotocol.ChannelData)
	start := independentprotocol.TransferStart{TransferID: "transfer-1", DeclaredItems: 1}
	if outcome := request(t, peer, data, independentprotocol.KindTransferStart, 1, start); outcome.Result != independentprotocol.ResultRecorded {
		t.Fatalf("start: %+v", outcome)
	}
	if outcome := request(t, peer, data, independentprotocol.KindTransferStart, 1, start); outcome.Result != independentprotocol.ResultDuplicate {
		t.Fatalf("retry: %+v", outcome)
	}
	start.DeclaredItems = 2
	if outcome := request(t, peer, data, independentprotocol.KindTransferStart, 1, start); outcome.Result != independentprotocol.ResultConflict {
		t.Fatalf("reused identity: %+v", outcome)
	}
	if declared := peer.State().Transfers[0].DeclaredItems; declared != 1 {
		t.Fatalf("conflict changed the transfer to %d items", declared)
	}
}

func TestEvidenceStateMustAgreeWithItsReference(t *testing.T) {
	peer := testPeer()
	data := testSession(independentprotocol.ChannelData)
	request(t, peer, data, independentprotocol.KindTransferStart, 1, independentprotocol.TransferStart{TransferID: "transfer-1", DeclaredItems: 1})
	outcome := request(t, peer, data, independentprotocol.KindItemSnapshot, 1, independentprotocol.ItemSnapshot{
		TransferID: "transfer-1", HandlingCaseID: "case-1", TransitID: "transit-1", SnapshotRevision: 1,
		EvidenceState: independentprotocol.EvidencePresent})
	if outcome.Result != independentprotocol.ResultRejected {
		t.Fatalf("evidence without a reference was accepted: %+v", outcome)
	}
	stop := request(t, peer, data, independentprotocol.KindTransferStop, 1, independentprotocol.TransferStop{TransferID: "transfer-1"})
	if stop.Detail != "transfer_count_mismatch" {
		t.Fatalf("short transfer completed: %+v", stop)
	}
}

// TestCancellationRacesDeliveryReceiptAndReconnect exists for the race
// detector: real sessions subscribe while statements are issued concurrently.
func TestCancellationRacesDeliveryReceiptAndReconnect(t *testing.T) {
	const items = 40
	peer := testPeer()
	peer.config.HeartbeatInterval = 5 * time.Millisecond
	peer.config.HeartbeatTimeout = 5 * time.Second
	ctx, cancel := context.WithCancel(context.Background())
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	served := make(chan error, 1)
	go func() { served <- peer.Serve(ctx, independentprotocol.ChannelControl, listener) }()

	var producers sync.WaitGroup
	for index := range items {
		producers.Go(func() {
			id := fmt.Sprintf("intercept-%d", index)
			if err := peer.Issue(intercept(id, "case-1")); err != nil {
				t.Error(err)
			}
			if err := peer.Issue(cancellation("cancel-"+id, "case-1", id)); err != nil {
				t.Error(err)
			}
		})
	}

	seen := make(map[string]uint64)
	var applied uint64
	for len(seen) < 2*items {
		connection := connect(t, listener.Addr().String())
		send(t, connection, independentprotocol.KindSubscribe, independentprotocol.Subscribe{PeerEpoch: 1, LastAppliedSequence: applied})
		// Reconnect after a few statements to interleave replay with issue.
		for received := 0; received < 9 && len(seen) < 2*items; {
			envelope, err := independentprotocol.ReadFrame(connection)
			if err != nil {
				t.Fatal(err)
			}
			if envelope.MessageKind != independentprotocol.KindControlStatement {
				continue
			}
			if envelope.SourceSequence != applied+1 {
				t.Fatalf("sequence %d followed %d", envelope.SourceSequence, applied)
			}
			applied = envelope.SourceSequence
			seen[envelope.MessageID] = applied
			received++
			send(t, connection, independentprotocol.KindStatementReceipt, independentprotocol.StatementReceipt{StatementID: envelope.MessageID})
		}
		if err := connection.Close(); err != nil {
			t.Fatal(err)
		}
	}
	producers.Wait()
	for index := range items {
		id := fmt.Sprintf("intercept-%d", index)
		if seen["cancel-"+id] <= seen[id] {
			t.Fatalf("cancellation of %s was sequenced before it", id)
		}
	}
	cancel()
	if err := <-served; err != nil {
		t.Fatal(err)
	}
}

func connect(t *testing.T, address string) net.Conn {
	t.Helper()
	connection, err := net.Dial("tcp", address)
	if err != nil {
		t.Fatal(err)
	}
	if err := connection.SetDeadline(time.Now().Add(10 * time.Second)); err != nil {
		t.Fatal(err)
	}
	nonce := randomHex()
	send(t, connection, independentprotocol.KindHello, independentprotocol.Hello{Principal: "test-consumer", ConsumerNonce: nonce})
	envelope, err := independentprotocol.ReadFrame(connection)
	if err != nil {
		t.Fatal(err)
	}
	challenge, err := independentprotocol.DecodeBody[independentprotocol.Challenge](envelope)
	if err != nil {
		t.Fatal(err)
	}
	send(t, connection, independentprotocol.KindAuthenticate, independentprotocol.Authenticate{
		ConsumerProof: independentprotocol.Proof([]byte("unit-test-key"), "consumer", independentprotocol.ChannelControl, "test-consumer", nonce, challenge.PeerNonce)})
	if envelope, err = independentprotocol.ReadFrame(connection); err != nil || envelope.MessageKind != independentprotocol.KindAuthenticated {
		t.Fatalf("authentication: %+v %v", envelope, err)
	}
	return connection
}

func send(t *testing.T, writer io.Writer, kind string, body any) {
	t.Helper()
	envelope, err := independentprotocol.NewEnvelope(independentprotocol.ChannelControl, kind, kind+randomHex(), nil, 0, 0, time.Now(), body)
	if err != nil {
		t.Fatal(err)
	}
	frame, err := independentprotocol.EncodeFrame(envelope)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := writer.Write(frame); err != nil {
		t.Fatal(err)
	}
}

func readOutcome(t *testing.T, current *session) independentprotocol.RequestOutcome {
	t.Helper()
	for {
		select {
		case frame := <-current.outbound:
			envelope, err := independentprotocol.ReadFrame(bytes.NewReader(frame))
			if err != nil {
				t.Fatal(err)
			}
			if envelope.MessageKind != independentprotocol.KindRequestOutcome {
				continue
			}
			outcome, err := independentprotocol.DecodeBody[independentprotocol.RequestOutcome](envelope)
			if err != nil {
				t.Fatal(err)
			}
			return outcome
		default:
			t.Fatal("request produced no outcome")
		}
	}
}
