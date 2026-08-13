package postaldevice

import (
	"testing"

	"customs-postal-logistics/simulator/internal/postalprotocol"
)

func TestIdempotencyCapacityAndClear(t *testing.T) {
	device := New()
	prepare := request(t, "PreparePostalRoute", "prepare-1", "operation-1", 4, 0, 7)
	first := handle(t, device, prepare)
	assertStatus(t, first.Responses[0], "Accepted")
	replay := handle(t, device, prepare)
	assertStatus(t, replay.Responses[0], "Accepted")
	conflict := prepare
	conflict.OwnerEpoch = 5
	conflict.CanonicalPayloadHash = prepare.CanonicalPayloadHash
	assertStatus(t, handle(t, device, conflict).Responses[0], "Conflict")

	second := request(t, "PreparePostalRoute", "prepare-2", "operation-2", 4, 1, 8)
	assertStatus(t, handle(t, device, second).Responses[0], "Rejected")
	clear := request(t, "ClearPostalRoute", "clear-1", "clear-operation-1", 4, 1, 7)
	assertStatus(t, handle(t, device, clear).Responses[0], "Cleared")
	if !device.Snapshot().ControllerReady {
		t.Fatal("clear did not release capacity-one slot")
	}
}

func TestRestartPreservesOwnerHighWaterAndInvalidatesUnknownOperations(t *testing.T) {
	device := New()
	prepare := request(t, "PreparePostalRoute", "prepare-1", "operation-1", 9, 0, 7)
	handle(t, device, prepare)
	device.Restart()
	if device.Snapshot().OwnerEpochHighWater != 9 {
		t.Fatal("restart lost owner epoch high-water")
	}
	stale := request(t, "PreparePostalRoute", "prepare-2", "operation-2", 8, 2, 7)
	assertStatus(t, handle(t, device, stale).Responses[0], "Rejected")
	query := statusRequest(t, "query-1", "operation-1", 9)
	assertStatus(t, handle(t, device, query).Responses[0], "Unknown")
}

func TestReplayAndHistoryUnavailable(t *testing.T) {
	device := New()
	prepare := request(t, "PreparePostalRoute", "prepare-1", "operation-1", 4, 0, 7)
	handle(t, device, prepare)
	clear := request(t, "ClearPostalRoute", "clear-1", "clear-operation-1", 4, 1, 7)
	handle(t, device, clear)
	subscribe := subscribeRequest(t, 1, 0)
	replay := handle(t, device, subscribe)
	if len(replay.Responses) != 2 || replay.Responses[0].SourceSequence != 1 || replay.Responses[1].SourceSequence != 2 {
		t.Fatalf("unexpected replay: %+v", replay.Responses)
	}
	wrongEpoch := subscribeRequest(t, 2, 0)
	unavailable := handle(t, device, wrongEpoch)
	if unavailable.Responses[0].MessageKind != "ObservationHistoryUnavailable" {
		t.Fatalf("epoch gap did not fail closed: %+v", unavailable.Responses[0])
	}
}

func TestRecognitionSharesDeviceSequenceAndHistory(t *testing.T) {
	device := New()
	routing := "NL-1000"
	observation, err := device.InjectRecognition(RecognitionInjection{
		ObservationID: "aaaaaaaa-0000-0000-0000-000000000001", RecognitionOutcome: "Recognized",
		PostalIdentifier: "s10:ITEM-1", RoutingCode: &routing,
	})
	if err != nil {
		t.Fatal(err)
	}
	if observation.SourceSequence != 1 || observation.PostalDeviceEpoch != 1 {
		t.Fatalf("recognition sequence=%d epoch=%d", observation.SourceSequence, observation.PostalDeviceEpoch)
	}
	prepare := request(t, "PreparePostalRoute", "prepare-1", "operation-1", 4, 1, 7)
	result := handle(t, device, prepare)
	if len(result.Responses) != 2 || result.Responses[1].SourceSequence != 2 {
		t.Fatalf("operation did not follow recognition in one source sequence: %+v", result.Responses)
	}
}

func request(t *testing.T, kind, requestID, operationID string, ownerEpoch, deviceEpoch uint64, port uint16) postalprotocol.Envelope {
	t.Helper()
	body := postalprotocol.RouteCommand{
		PostalSortCaseID: "aaaaaaaa-0000-0000-0000-000000000001",
		RouteIntentID:    "bbbbbbbb-0000-0000-0000-000000000001",
		CaseRevision:     4, PhysicalPort: port, ExceptionRoute: port == 63,
	}
	envelope, err := postalprotocol.NewEnvelope(kind, requestID, nil, &operationID, ownerEpoch, deviceEpoch, 0, body)
	if err != nil {
		t.Fatal(err)
	}
	return envelope
}

func statusRequest(t *testing.T, requestID, operationID string, ownerEpoch uint64) postalprotocol.Envelope {
	t.Helper()
	envelope, err := postalprotocol.NewEnvelope(
		"GetPostalOperationStatus", requestID, nil, &operationID, ownerEpoch, 0, 0, struct{}{})
	if err != nil {
		t.Fatal(err)
	}
	return envelope
}

func subscribeRequest(t *testing.T, deviceEpoch, sequence uint64) postalprotocol.Envelope {
	t.Helper()
	envelope, err := postalprotocol.NewEnvelope(
		"SubscribeObservations", "subscribe", nil, nil, 4, deviceEpoch, sequence,
		postalprotocol.Subscribe{LastAppliedDeviceEpoch: deviceEpoch, LastAppliedSourceSequence: sequence})
	if err != nil {
		t.Fatal(err)
	}
	return envelope
}

func handle(t *testing.T, device *Device, request postalprotocol.Envelope) Result {
	t.Helper()
	result, err := device.Handle(request)
	if err != nil {
		t.Fatal(err)
	}
	return result
}

func assertStatus(t *testing.T, envelope postalprotocol.Envelope, expected string) {
	t.Helper()
	status, err := postalprotocol.DecodeBody[postalprotocol.Status](envelope)
	if err != nil {
		t.Fatal(err)
	}
	if status.Status != expected {
		t.Fatalf("status=%s, want %s (%s)", status.Status, expected, status.Detail)
	}
}
