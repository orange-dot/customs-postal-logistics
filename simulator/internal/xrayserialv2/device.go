package xrayserialv2

import "sync"

type operation struct {
	payloadHash string
	kind        OperationKind
	status      Status
}

type Device struct {
	mu            sync.Mutex
	epoch         uint64
	maxOwnerEpoch uint64
	operations    map[string]operation
	active        string
	dropResponse  bool
}

func NewDevice() *Device {
	return &Device{epoch: 1, operations: make(map[string]operation)}
}

func (device *Device) Epoch() uint64 {
	device.mu.Lock()
	defer device.mu.Unlock()
	return device.epoch
}

func (device *Device) Restart() uint64 {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.epoch++
	device.operations = make(map[string]operation)
	device.active = ""
	return device.epoch
}

func (device *Device) DropNextResponse() {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.dropResponse = true
}

func (device *Device) Apply(request Message) (Message, bool) {
	device.mu.Lock()
	defer device.mu.Unlock()
	if request.FrameKind == StatusRequest {
		return device.status(request), false
	}
	result := Message{
		FrameKind: OperationResult, OperationID: request.OperationID,
		PayloadHash: request.PayloadHash, DeviceEpoch: device.epoch,
		LineOwnerEpoch: request.LineOwnerEpoch, OperationKind: request.OperationKind,
	}
	switch {
	case request.LineOwnerEpoch < device.maxOwnerEpoch:
		result.Status = StaleOwnerEpoch
	case request.LineOwnerEpoch == device.maxOwnerEpoch && device.maxOwnerEpoch != 0:
		if existing, ok := device.operations[request.OperationID]; ok {
			result.Status = existing.status
			if existing.payloadHash != request.PayloadHash || existing.kind != request.OperationKind {
				result.Status = OperationConflict
			}
		} else {
			result.Status = device.accept(request)
		}
	default:
		device.maxOwnerEpoch = request.LineOwnerEpoch
		result.Status = device.accept(request)
	}
	drop := device.dropResponse
	device.dropResponse = false
	return result, drop
}

func (device *Device) accept(request Message) Status {
	if existing, ok := device.operations[request.OperationID]; ok {
		if existing.payloadHash != request.PayloadHash || existing.kind != request.OperationKind {
			return OperationConflict
		}
		return existing.status
	}
	if device.active != "" && request.OperationKind == Handoff {
		return DeviceBusy
	}
	status := Completed
	switch request.OperationKind {
	case Handoff:
		status = Accepted
		device.active = request.OperationID
	case Acquisition, Clear:
		status = Completed
	case Return:
		status = ReturnReady
		device.active = ""
	}
	device.operations[request.OperationID] = operation{
		payloadHash: request.PayloadHash, kind: request.OperationKind, status: status,
	}
	return status
}

func (device *Device) status(request Message) Message {
	result := Message{
		FrameKind: OperationResult, OperationID: request.OperationID,
		DeviceEpoch: device.epoch, OperationKind: GetStatus,
	}
	if request.DeviceEpoch != device.epoch {
		result.Status = OperationUnknownAfterRestart
		return result
	}
	existing, ok := device.operations[request.OperationID]
	if !ok {
		result.Status = NotSeen
		return result
	}
	result.PayloadHash = existing.payloadHash
	result.OperationKind = existing.kind
	result.Status = existing.status
	return result
}
