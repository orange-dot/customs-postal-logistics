package matrixpeer

import (
	"encoding/binary"
	"encoding/json"
	"net"
	"testing"
	"time"
)

func TestWireReassemblesSplitPrefixAndPayload(t *testing.T) {
	envelope := subscription("decisions", "subscription-synthetic-001")
	frame, err := Encode(envelope)
	if err != nil {
		t.Fatal(err)
	}
	left, right := net.Pipe()
	done := make(chan error, 1)
	go func() {
		defer left.Close()
		for _, part := range [][]byte{frame[:1], frame[1:3], frame[3:8], frame[8:]} {
			if _, err := left.Write(part); err != nil {
				done <- err
				return
			}
		}
		done <- nil
	}()
	got, err := Read(right)
	_ = right.Close()
	if err != nil {
		t.Fatal(err)
	}
	if err := <-done; err != nil {
		t.Fatal(err)
	}
	if got.MessageID != envelope.MessageID || got.Role != envelope.Role {
		t.Fatalf("unexpected envelope %#v", got)
	}
}

func TestServerKeepsSubscriptionFamiliesSeparateAcrossFragmentation(t *testing.T) {
	for _, fragmentation := range []Fragmentation{WholeFrame, SingleByte, SplitPrefix, Coalesced} {
		t.Run(string(fragmentation), func(t *testing.T) {
			server, err := Listen("127.0.0.1:0", Scenario{Fragmentation: fragmentation, Fault: NoFault})
			if err != nil {
				t.Fatal(err)
			}
			defer server.Close()

			decisions := connectAndRead(t, server.Addr().String(), "decisions", 2)
			for _, event := range decisions {
				if event.Kind != "decision" || event.Role != "decisions" {
					t.Fatalf("decision subscriber received %#v", event)
				}
			}
			evidence := connectAndRead(t, server.Addr().String(), "evidence", 2)
			for _, event := range evidence {
				if event.Kind != "evidence-reference" || event.Role != "evidence" {
					t.Fatalf("evidence subscriber received %#v", event)
				}
			}
		})
	}
}

func TestServerClosedStreamFaults(t *testing.T) {
	tests := []struct {
		fault Fault
		read  int
	}{
		{fault: UnsupportedKind, read: 1},
		{fault: InvalidBody, read: 1},
		{fault: EarlyClose, read: 1},
		{fault: StalledFrame, read: 1},
		{fault: Duplicate, read: 3},
		{fault: Delayed, read: 2},
		{fault: Reordered, read: 2},
		{fault: Uncorrelated, read: 1},
		{fault: WrongLength, read: 1},
	}
	for _, test := range tests {
		t.Run(string(test.fault), func(t *testing.T) {
			server, err := Listen("127.0.0.1:0", Scenario{
				Fragmentation: SingleByte,
				Fault:         test.fault,
				Delay:         15 * time.Millisecond,
			})
			if err != nil {
				t.Fatal(err)
			}
			defer server.Close()
			connection, err := net.DialTimeout("tcp", server.Addr().String(), time.Second)
			if err != nil {
				t.Fatal(err)
			}
			defer connection.Close()
			if err := Write(connection, subscription("decisions", "subscription-synthetic-fault")); err != nil {
				t.Fatal(err)
			}
			_ = connection.SetReadDeadline(time.Now().Add(100 * time.Millisecond))
			messages := make([]Envelope, 0, test.read)
			var readErr error
			for range test.read {
				var message Envelope
				message, readErr = Read(connection)
				if readErr != nil {
					break
				}
				messages = append(messages, message)
			}
			switch test.fault {
			case UnsupportedKind:
				if readErr != nil || messages[0].Kind != "synthetic-unsupported" {
					t.Fatalf("unsupported kind fault was not visible: %#v, %v", messages, readErr)
				}
			case Duplicate:
				if readErr != nil || messages[0].MessageID != messages[2].MessageID {
					t.Fatalf("duplicate fault was not visible: %#v, %v", messages, readErr)
				}
			case Reordered:
				if readErr != nil || messages[0].SourceTime <= messages[1].SourceTime {
					t.Fatalf("reorder fault was not visible: %#v, %v", messages, readErr)
				}
			case Uncorrelated:
				if readErr != nil || messages[0].CorrelationID != "" {
					t.Fatalf("uncorrelated fault was not visible: %#v, %v", messages, readErr)
				}
			case Delayed:
				if readErr != nil || len(messages) != 2 {
					t.Fatalf("delayed messages were not delivered: %#v, %v", messages, readErr)
				}
			case InvalidBody, EarlyClose, StalledFrame, WrongLength:
				if readErr == nil {
					t.Fatalf("fault %s unexpectedly decoded", test.fault)
				}
			case NoFault:
			}
		})
	}
}

func TestReadRejectsUnboundedFrame(t *testing.T) {
	var prefix [4]byte
	binary.BigEndian.PutUint32(prefix[:], MaxFrameBytes+1)
	if _, err := Read(&fixedReader{value: prefix[:]}); err == nil {
		t.Fatal("unbounded frame was accepted")
	}
}

func TestScenarioMessagePrefixProducesStableMessageIDs(t *testing.T) {
	messages := roleMessages("decisions", "sim-016-matrix")
	if len(messages) != 2 || messages[0].MessageID != "sim-016-matrix-001" || messages[1].MessageID != "sim-016-matrix-002" {
		t.Fatalf("scenario message IDs=%v", []string{messages[0].MessageID, messages[1].MessageID})
	}
}

func connectAndRead(t *testing.T, address, role string, count int) []Envelope {
	t.Helper()
	connection, err := net.DialTimeout("tcp", address, time.Second)
	if err != nil {
		t.Fatal(err)
	}
	defer connection.Close()
	if err := Write(connection, subscription(role, "subscription-synthetic-"+role)); err != nil {
		t.Fatal(err)
	}
	_ = connection.SetReadDeadline(time.Now().Add(time.Second))
	messages := make([]Envelope, 0, count)
	for range count {
		message, err := Read(connection)
		if err != nil {
			t.Fatal(err)
		}
		messages = append(messages, message)
	}
	return messages
}

func subscription(role, messageID string) Envelope {
	return Envelope{
		Version: "matrix-synthetic-v1", Kind: "subscribe", Role: role,
		MessageID: messageID, SourceTime: "2026-08-11T09:59:59Z",
		Body: json.RawMessage(`{"mode":"stream"}`),
	}
}

type fixedReader struct{ value []byte }

func (reader *fixedReader) Read(buffer []byte) (int, error) {
	if len(reader.value) == 0 {
		return 0, net.ErrClosed
	}
	count := copy(buffer, reader.value)
	reader.value = reader.value[count:]
	return count, nil
}
