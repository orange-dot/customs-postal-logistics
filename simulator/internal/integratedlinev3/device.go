package integratedlinev3

import (
	"sync"

	"customs-postal-logistics/simulator/internal/modbustcp"
)

const (
	CommandStart       = uint16(100)
	CommandRegisters   = uint16(20)
	V2CommandRegisters = uint16(18)
	AckStart           = uint16(100)
	AckRegisters       = uint16(20)
	V2AckRegisters     = uint16(10)
	SnapshotStart      = uint16(200)
	SnapshotRegisters  = uint16(45)
	V2PrefixRegisters  = 34
)

type CommandKind uint16

const (
	CommandNone CommandKind = iota
	HandoffToXray
	DP2Release
	DP2Inspection
	DP2Hold
	PostalPlannedRoute
	PostalExceptionRoute
)

type CommandStatus uint16

const (
	StatusNone CommandStatus = iota
	StatusAccepted
	StatusCompleted
	StatusStaleEpoch
	StatusConflict
	StatusRejected
	StatusFault
)

type Snapshot struct {
	PlantDeviceEpoch      uint64 `json:"plantDeviceEpoch"`
	Sequence              uint64 `json:"sequence"`
	PostalOccupancyCount  uint16 `json:"postalOccupancyCount"`
	ObservedPort          uint16 `json:"observedPort"`
	PlannedConfirmation   bool   `json:"plannedConfirmation"`
	ExceptionConfirmation bool   `json:"exceptionConfirmation"`
	WrongRoute            bool   `json:"wrongRoute"`
	FullChute             bool   `json:"fullChute"`
	OccupancyMismatch     bool   `json:"occupancyMismatch"`
	PlantFault            bool   `json:"plantFault"`
}

type Faults struct {
	ResponseLoss      bool `json:"responseLoss"`
	WrongRoute        bool `json:"wrongRoute"`
	FullChute         bool `json:"fullChute"`
	OccupancyMismatch bool `json:"occupancyMismatch"`
	PlantFault        bool `json:"plantFault"`
}

type Device struct {
	mu            sync.Mutex
	connected     bool
	maxOwnerEpoch uint64
	lastSequence  uint64
	lastEffect    uint64
	lastPayload   uint64
	ackEpoch      uint64
	ackSequence   uint64
	ackEffect     uint64
	ackPayload    uint64
	ackPort       uint16
	ackStatus     CommandStatus
	ackSeen       bool
	ackException  bool
	snapshot      Snapshot
	faults        Faults
}

func New() *Device {
	return &Device{connected: true, snapshot: Snapshot{PlantDeviceEpoch: 1, Sequence: 2}}
}

func (device *Device) Connected() bool {
	device.mu.Lock()
	defer device.mu.Unlock()
	return device.connected
}

func (device *Device) SetConnected(value bool) {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.connected = value
}

func (device *Device) SetFaults(faults Faults) {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.faults = faults
}

func (device *Device) SetPostalOccupancy(count uint16) {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.snapshot.PostalOccupancyCount = count
	device.snapshot.Sequence += 2
}

func (device *Device) Restart() {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.snapshot.PlantDeviceEpoch++
	device.snapshot.Sequence += 2
	device.ackStatus = StatusNone
	device.ackSeen = false
}

func (device *Device) Snapshot() Snapshot {
	device.mu.Lock()
	defer device.mu.Unlock()
	return device.snapshot
}

func (device *Device) ReadCoils(_, _ uint16, _ string) ([]bool, error) {
	return nil, modbustcp.ErrIllegalAddress
}

func (device *Device) ReadDiscreteInputs(_, _ uint16, _ string) ([]bool, error) {
	return nil, modbustcp.ErrIllegalAddress
}

func (device *Device) ReadHoldingRegisters(_, _ uint16, _ string) ([]uint16, error) {
	return nil, modbustcp.ErrIllegalAddress
}

func (device *Device) WriteCoil(_ uint16, _ bool, _ string) error {
	return modbustcp.ErrIllegalAddress
}

func (device *Device) WriteHoldingRegister(_, _ uint16, _ string) error {
	return modbustcp.ErrIllegalAddress
}

func (device *Device) WriteHoldingRegisters(address uint16, values []uint16, _ string) error {
	if address != CommandStart || (len(values) != int(CommandRegisters) && len(values) != int(V2CommandRegisters)) {
		return modbustcp.ErrIllegalAddress
	}
	legacy := len(values) == int(V2CommandRegisters)
	commitIndex := 19
	if legacy {
		commitIndex = 17
	}
	if values[commitIndex] != 1 {
		return modbustcp.ErrIllegalValue
	}
	epoch := decode64(values[0:4])
	sequence := decode64(values[4:8])
	effect := decode64(values[8:12])
	payload := decode64(values[12:16])
	kind := CommandKind(values[16])
	port := uint16(0)
	exceptionFlag := false
	if !legacy {
		port = values[17]
		exceptionFlag = values[18] == 1
	}
	if epoch == 0 || sequence == 0 || effect == 0 || payload == 0 ||
		kind < HandoffToXray || kind > PostalExceptionRoute {
		return modbustcp.ErrIllegalValue
	}
	if (kind == PostalPlannedRoute || kind == PostalExceptionRoute) && port == 0 {
		return modbustcp.ErrIllegalValue
	}
	if legacy && kind >= PostalPlannedRoute {
		return modbustcp.ErrIllegalValue
	}
	if !legacy && (kind == PostalExceptionRoute) != exceptionFlag && kind >= PostalPlannedRoute {
		return modbustcp.ErrIllegalValue
	}

	device.mu.Lock()
	defer device.mu.Unlock()
	if !device.connected {
		return modbustcp.ErrDisconnected
	}
	device.ackEpoch = epoch
	device.ackSequence = sequence
	device.ackEffect = effect
	device.ackPayload = payload
	device.ackPort = port
	device.ackException = exceptionFlag
	device.ackSeen = true
	switch {
	case epoch < device.maxOwnerEpoch:
		device.ackStatus = StatusStaleEpoch
	case epoch == device.maxOwnerEpoch && sequence < device.lastSequence:
		device.ackStatus = StatusStaleEpoch
	case epoch == device.maxOwnerEpoch && sequence == device.lastSequence &&
		(effect != device.lastEffect || payload != device.lastPayload):
		device.ackStatus = StatusConflict
	case epoch == device.maxOwnerEpoch && sequence == device.lastSequence:
		device.ackStatus = StatusAccepted
	default:
		device.maxOwnerEpoch = epoch
		device.lastSequence = sequence
		device.lastEffect = effect
		device.lastPayload = payload
		device.apply(kind, port)
	}
	if device.faults.ResponseLoss {
		device.faults.ResponseLoss = false
		return modbustcp.ErrDisconnected
	}
	return nil
}

func (device *Device) apply(kind CommandKind, port uint16) {
	if device.faults.PlantFault {
		device.ackStatus = StatusFault
		device.snapshot.PlantFault = true
		return
	}
	if device.faults.FullChute {
		device.ackStatus = StatusRejected
		device.snapshot.FullChute = true
		return
	}
	device.ackStatus = StatusAccepted
	if kind < PostalPlannedRoute {
		return
	}
	device.snapshot.ObservedPort = port
	device.snapshot.PlannedConfirmation = kind == PostalPlannedRoute
	device.snapshot.ExceptionConfirmation = kind == PostalExceptionRoute
	device.snapshot.WrongRoute = device.faults.WrongRoute
	device.snapshot.OccupancyMismatch = device.faults.OccupancyMismatch
	device.snapshot.Sequence += 2
}

func (device *Device) ReadInputRegisters(address, quantity uint16, _ string) ([]uint16, error) {
	device.mu.Lock()
	defer device.mu.Unlock()
	if !device.connected {
		return nil, modbustcp.ErrDisconnected
	}
	switch {
	case address == AckStart && quantity == V2AckRegisters:
		result := make([]uint16, V2AckRegisters)
		encode64(result[0:4], device.ackEpoch)
		encode64(result[4:8], device.ackSequence)
		result[8] = uint16(device.ackStatus)
		if device.ackSeen {
			result[9] = 1
		}
		return result, nil
	case address == AckStart && quantity == AckRegisters:
		result := make([]uint16, AckRegisters)
		encode64(result[0:4], device.ackEpoch)
		encode64(result[4:8], device.ackSequence)
		encode64(result[8:12], device.ackEffect)
		encode64(result[12:16], device.ackPayload)
		result[16] = device.ackPort
		result[17] = uint16(device.ackStatus)
		if device.ackSeen {
			result[18] = 1
		}
		if device.ackException {
			result[19] = 1
		}
		return result, nil
	case address == SnapshotStart && (quantity == V2PrefixRegisters || quantity == SnapshotRegisters):
		return device.snapshotRegisters()[:quantity], nil
	default:
		return nil, modbustcp.ErrIllegalAddress
	}
}

func (device *Device) snapshotRegisters() []uint16 {
	result := make([]uint16, SnapshotRegisters)
	encode64(result[0:4], device.snapshot.PlantDeviceEpoch)
	encode64(result[4:8], device.snapshot.Sequence)
	result[31] = 4
	result[32] = device.snapshot.PostalOccupancyCount
	encode64(result[34:38], device.snapshot.PlantDeviceEpoch)
	encode64(result[38:42], device.snapshot.Sequence)
	result[42] = device.snapshot.PostalOccupancyCount
	result[43] = device.snapshot.ObservedPort
	if device.snapshot.PlannedConfirmation {
		result[44] |= 1
	}
	if device.snapshot.ExceptionConfirmation {
		result[44] |= 2
	}
	if device.snapshot.WrongRoute {
		result[44] |= 4
	}
	if device.snapshot.FullChute {
		result[44] |= 8
	}
	if device.snapshot.OccupancyMismatch {
		result[44] |= 16
	}
	if device.snapshot.PlantFault {
		result[44] |= 32
	}
	return result
}

func encode64(destination []uint16, value uint64) {
	for index := range 4 {
		destination[index] = uint16(value >> (48 - index*16))
	}
}

func decode64(source []uint16) uint64 {
	var value uint64
	for _, register := range source {
		value = value<<16 | uint64(register)
	}
	return value
}
