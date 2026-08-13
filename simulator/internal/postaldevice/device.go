package postaldevice

import (
	"errors"
	"fmt"
	"sync"

	"customs-postal-logistics/simulator/internal/postalprotocol"
)

const historyCapacity = 32

type Faults struct {
	ResponseLoss        bool `json:"responseLoss"`
	ControllerRejection bool `json:"controllerRejection"`
	ControllerFault     bool `json:"controllerFault"`
	FullChute           bool `json:"fullChute"`
}

type RecognitionInjection struct {
	ObservationID      string  `json:"observationId"`
	RecognitionOutcome string  `json:"recognitionOutcome"`
	PostalIdentifier   string  `json:"postalIdentifier"`
	RoutingCode        *string `json:"routingCode"`
}

type Snapshot struct {
	DeviceEpoch         uint64 `json:"deviceEpoch"`
	SourceSequence      uint64 `json:"sourceSequence"`
	OwnerEpochHighWater uint64 `json:"ownerEpochHighWater"`
	ActiveOperationID   string `json:"activeOperationId"`
	ControllerReady     bool   `json:"controllerReady"`
	HistoryCount        int    `json:"historyCount"`
}

type Result struct {
	Responses    []postalprotocol.Envelope
	DropResponse bool
}

type operation struct {
	kind        string
	payloadHash string
	ownerEpoch  uint64
	deviceEpoch uint64
	status      postalprotocol.Status
}

type Device struct {
	mu                  sync.Mutex
	deviceEpoch         uint64
	sourceSequence      uint64
	ownerEpochHighWater uint64
	activeOperationID   string
	operations          map[string]operation
	history             []postalprotocol.Envelope
	faults              Faults
}

func New() *Device {
	return &Device{deviceEpoch: 1, operations: make(map[string]operation)}
}

func (device *Device) Handle(request postalprotocol.Envelope) (Result, error) {
	device.mu.Lock()
	defer device.mu.Unlock()
	switch request.MessageKind {
	case "PreparePostalRoute", "ClearPostalRoute":
		return device.handleOperation(request)
	case "GetPostalOperationStatus":
		return device.handleStatus(request)
	case "SubscribeObservations":
		return device.handleSubscribe(request)
	default:
		return Result{}, fmt.Errorf("request kind %q is not accepted by the postal device", request.MessageKind)
	}
}

func (device *Device) Restart() {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.deviceEpoch++
	device.sourceSequence = 0
	device.activeOperationID = ""
	device.history = nil
	device.faults = Faults{}
}

func (device *Device) SetFaults(faults Faults) {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.faults = faults
}

func (device *Device) InjectRecognition(input RecognitionInjection) (postalprotocol.Envelope, error) {
	device.mu.Lock()
	defer device.mu.Unlock()
	if input.ObservationID == "" || input.PostalIdentifier == "" {
		return postalprotocol.Envelope{}, errors.New("recognition observation and postal identifier are required")
	}
	switch input.RecognitionOutcome {
	case "Recognized", "NoRead", "Ambiguous", "TimedOut", "IdentityMismatch":
	default:
		return postalprotocol.Envelope{}, fmt.Errorf("unknown recognition outcome %q", input.RecognitionOutcome)
	}
	device.sourceSequence++
	observation := postalprotocol.Observation{
		ObservationID: input.ObservationID, RecognitionOutcome: &input.RecognitionOutcome,
		PostalIdentifier: &input.PostalIdentifier, RoutingCode: input.RoutingCode,
		ControllerReady: device.activeOperationID == "",
	}
	envelope, err := postalprotocol.NewEnvelope(
		"PostalObservation", input.ObservationID, nil, nil, device.ownerEpochHighWater,
		device.deviceEpoch, device.sourceSequence, observation)
	if err != nil {
		return postalprotocol.Envelope{}, err
	}
	device.appendHistory(envelope)
	return envelope, nil
}

func (device *Device) Snapshot() Snapshot {
	device.mu.Lock()
	defer device.mu.Unlock()
	return Snapshot{
		DeviceEpoch: device.deviceEpoch, SourceSequence: device.sourceSequence,
		OwnerEpochHighWater: device.ownerEpochHighWater, ActiveOperationID: device.activeOperationID,
		ControllerReady: device.activeOperationID == "", HistoryCount: len(device.history),
	}
}

func (device *Device) handleOperation(request postalprotocol.Envelope) (Result, error) {
	if request.TargetOperationID == nil || *request.TargetOperationID == "" {
		return Result{}, errors.New("operation request requires targetOperationId")
	}
	command, err := postalprotocol.DecodeBody[postalprotocol.RouteCommand](request)
	if err != nil {
		return Result{}, err
	}
	operationID := *request.TargetOperationID
	if existing, found := device.operations[operationID]; found {
		if existing.payloadHash != request.CanonicalPayloadHash || existing.ownerEpoch != request.OwnerEpoch {
			return device.operationResponse(request, postalprotocol.Status{
				Status: "Conflict", Detail: "operation-id-reused-with-another-hash-or-owner",
				AppliedDeviceEpoch: device.deviceEpoch, AppliedSourceSequence: device.sourceSequence,
			}, false)
		}
		if existing.deviceEpoch != device.deviceEpoch {
			return device.operationResponse(request, postalprotocol.Status{
				Status: "Unknown", Detail: "operation-belongs-to-previous-device-epoch",
				AppliedDeviceEpoch: device.deviceEpoch, AppliedSourceSequence: device.sourceSequence,
			}, false)
		}
		return device.operationResponse(request, existing.status, false)
	}
	if request.OwnerEpoch == 0 || request.OwnerEpoch < device.ownerEpochHighWater {
		return device.operationResponse(request, postalprotocol.Status{
			Status: "Rejected", Detail: "stale-owner-epoch",
			AppliedDeviceEpoch: device.deviceEpoch, AppliedSourceSequence: device.sourceSequence,
		}, false)
	}
	if request.PostalDeviceEpoch != 0 && request.PostalDeviceEpoch != device.deviceEpoch {
		return device.operationResponse(request, postalprotocol.Status{
			Status: "Unknown", Detail: "device-epoch-mismatch",
			AppliedDeviceEpoch: device.deviceEpoch, AppliedSourceSequence: device.sourceSequence,
		}, false)
	}
	if command.PostalSortCaseID == "" || command.RouteIntentID == "" || command.CaseRevision <= 0 || command.PhysicalPort == 0 {
		return Result{}, errors.New("route command fields are invalid")
	}
	if request.OwnerEpoch > device.ownerEpochHighWater {
		device.ownerEpochHighWater = request.OwnerEpoch
	}

	status := postalprotocol.Status{Status: "Accepted", Detail: "accepted", AppliedDeviceEpoch: device.deviceEpoch}
	switch request.MessageKind {
	case "PreparePostalRoute":
		switch {
		case device.activeOperationID != "":
			status.Status = "Rejected"
			status.Detail = "controller-capacity-one"
		case device.faults.ControllerRejection:
			status.Status = "Rejected"
			status.Detail = "controller-rejection"
			device.faults.ControllerRejection = false
		case device.faults.ControllerFault:
			status.Status = "Faulted"
			status.Detail = "controller-fault"
			device.faults.ControllerFault = false
		case device.faults.FullChute:
			status.Status = "Rejected"
			status.Detail = "full-chute"
			device.faults.FullChute = false
		default:
			device.activeOperationID = operationID
		}
	case "ClearPostalRoute":
		if device.activeOperationID == "" {
			status.Status = "Unknown"
			status.Detail = "controller-slot-not-proven-occupied"
		} else {
			status.Status = "Cleared"
			status.Detail = "controller-cleared"
			device.activeOperationID = ""
		}
	}
	observation, err := device.appendOperationObservation(operationID, status, command.PhysicalPort)
	if err != nil {
		return Result{}, err
	}
	status.AppliedSourceSequence = device.sourceSequence
	device.operations[operationID] = operation{
		kind: request.MessageKind, payloadHash: request.CanonicalPayloadHash, ownerEpoch: request.OwnerEpoch,
		deviceEpoch: device.deviceEpoch, status: status,
	}
	result, err := device.operationResponse(request, status, device.faults.ResponseLoss)
	if err != nil {
		return Result{}, err
	}
	result.Responses = append(result.Responses, observation)
	device.faults.ResponseLoss = false
	return result, nil
}

func (device *Device) handleStatus(request postalprotocol.Envelope) (Result, error) {
	if request.TargetOperationID == nil || *request.TargetOperationID == "" {
		return Result{}, errors.New("status query requires targetOperationId")
	}
	status := postalprotocol.Status{
		Status: "NotSeen", Detail: "operation-not-seen",
		AppliedDeviceEpoch: device.deviceEpoch, AppliedSourceSequence: device.sourceSequence,
	}
	if existing, found := device.operations[*request.TargetOperationID]; found {
		if existing.deviceEpoch == device.deviceEpoch && existing.ownerEpoch == request.OwnerEpoch {
			status = existing.status
		} else {
			status.Status = "Unknown"
			status.Detail = "operation-owner-or-device-epoch-mismatch"
		}
	}
	return device.operationResponse(request, status, false)
}

func (device *Device) handleSubscribe(request postalprotocol.Envelope) (Result, error) {
	subscribe, err := postalprotocol.DecodeBody[postalprotocol.Subscribe](request)
	if err != nil {
		return Result{}, err
	}
	if subscribe.LastAppliedDeviceEpoch != device.deviceEpoch {
		return device.historyUnavailable(request, "device-epoch-mismatch")
	}
	if subscribe.LastAppliedSourceSequence > device.sourceSequence {
		return device.historyUnavailable(request, "source-sequence-reordered")
	}
	if subscribe.LastAppliedSourceSequence == device.sourceSequence {
		return device.operationResponse(request, postalprotocol.Status{
			Status: "Accepted", Detail: "observation-stream-current",
			AppliedDeviceEpoch: device.deviceEpoch, AppliedSourceSequence: device.sourceSequence,
		}, false)
	}
	if len(device.history) == 0 || subscribe.LastAppliedSourceSequence+1 < device.history[0].SourceSequence {
		return device.historyUnavailable(request, "observation-history-gap")
	}
	responses := make([]postalprotocol.Envelope, 0, len(device.history))
	for _, observation := range device.history {
		if observation.SourceSequence > subscribe.LastAppliedSourceSequence {
			responses = append(responses, observation)
		}
	}
	return Result{Responses: responses}, nil
}

func (device *Device) appendOperationObservation(operationID string, status postalprotocol.Status, port uint16) (postalprotocol.Envelope, error) {
	device.sourceSequence++
	statusValue := status.Status
	observationID := fmt.Sprintf(
		"00000000-0000-0000-%04x-%012x", device.deviceEpoch&0xffff, device.sourceSequence&0xffffffffffff)
	body := postalprotocol.Observation{
		ObservationID: observationID, OperationID: &operationID, OperationStatus: &statusValue,
		AcceptedPort: &port, ControllerReady: device.activeOperationID == "",
		ControllerFault: status.Detail == "controller-fault", FullChute: status.Detail == "full-chute",
	}
	envelope, err := postalprotocol.NewEnvelope(
		"PostalObservation", observationID, nil, &operationID, device.ownerEpochHighWater,
		device.deviceEpoch, device.sourceSequence, body)
	if err != nil {
		return postalprotocol.Envelope{}, err
	}
	device.appendHistory(envelope)
	return envelope, nil
}

func (device *Device) appendHistory(envelope postalprotocol.Envelope) {
	device.history = append(device.history, envelope)
	if len(device.history) > historyCapacity {
		device.history = device.history[len(device.history)-historyCapacity:]
	}
}

func (device *Device) operationResponse(request postalprotocol.Envelope, status postalprotocol.Status, drop bool) (Result, error) {
	responseID := "response-" + request.RequestMessageID
	operationID := request.TargetOperationID
	response, err := postalprotocol.NewEnvelope(
		"PostalOperationStatus", responseID, &request.RequestMessageID, operationID,
		request.OwnerEpoch, device.deviceEpoch, device.sourceSequence, status)
	if err != nil {
		return Result{}, err
	}
	return Result{Responses: []postalprotocol.Envelope{response}, DropResponse: drop}, nil
}

func (device *Device) historyUnavailable(request postalprotocol.Envelope, detail string) (Result, error) {
	status := postalprotocol.Status{
		Status: "Unknown", Detail: detail,
		AppliedDeviceEpoch: device.deviceEpoch, AppliedSourceSequence: device.sourceSequence,
	}
	responseID := "history-unavailable-" + request.RequestMessageID
	response, err := postalprotocol.NewEnvelope(
		"ObservationHistoryUnavailable", responseID, &request.RequestMessageID, nil,
		request.OwnerEpoch, device.deviceEpoch, device.sourceSequence, status)
	if err != nil {
		return Result{}, err
	}
	return Result{Responses: []postalprotocol.Envelope{response}}, nil
}
