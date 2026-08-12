package integratedline

import (
	"errors"
	"slices"
	"sync"

	"customs-postal-logistics/simulator/internal/modbustcp"
)

const (
	CommandStart      = uint16(100)
	CommandRegisters  = uint16(18)
	AckStart          = uint16(100)
	AckRegisters      = uint16(10)
	SnapshotStart     = uint16(200)
	SnapshotRegisters = uint16(34)
	MaxCandidates     = 4
)

type CommandKind uint16

const (
	CommandNone CommandKind = iota
	HandoffToXray
	DP2Release
	DP2Inspection
	DP2Hold
)

type CommandStatus uint16

const (
	StatusNone CommandStatus = iota
	StatusAccepted
	StatusCompleted
	StatusStaleEpoch
	StatusConflict
	StatusRejected
)

type Confirmation uint16

const (
	NoConfirmation Confirmation = iota
	ReleasedHandoffConfirmed
	CustomsInspectionConfirmed
	CustomsHoldConfirmed
)

type Snapshot struct {
	Epoch                uint64       `json:"epoch"`
	Sequence             uint64       `json:"sequence"`
	SourceRevision       uint64       `json:"sourceRevision"`
	FreshnessMS          uint16       `json:"freshnessMs"`
	CandidateHashes      []uint64     `json:"candidateHashes"`
	CandidateOverflow    bool         `json:"candidateOverflow"`
	UpstreamBoundary     bool         `json:"upstreamBoundary"`
	DownstreamBoundary   bool         `json:"downstreamBoundary"`
	DP2OccupancyCount    uint16       `json:"dp2OccupancyCount"`
	DP2OccupancyCoherent bool         `json:"dp2OccupancyCoherent"`
	Confirmation         Confirmation `json:"confirmation"`
}

type Faults struct {
	TornSnapshot bool
	ResponseLoss bool
}

type Device struct {
	mu            sync.Mutex
	connected     bool
	maxOwnerEpoch uint64
	ackEpoch      uint64
	ackSequence   uint64
	ackStatus     CommandStatus
	ackSeen       bool
	lastSequence  uint64
	lastEffect    uint64
	lastPayload   uint64
	snapshot      Snapshot
	faults        Faults
}

func New() *Device {
	return &Device{
		connected: true,
		snapshot:  Snapshot{Epoch: 1, Sequence: 2, DP2OccupancyCoherent: true},
	}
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

func (device *Device) SetSnapshot(snapshot Snapshot) error {
	if snapshot.Sequence%2 != 0 {
		return errors.New("stable snapshot sequence must be even")
	}
	if len(snapshot.CandidateHashes) > MaxCandidates && !snapshot.CandidateOverflow {
		return errors.New("candidate overflow must be explicit")
	}
	device.mu.Lock()
	defer device.mu.Unlock()
	snapshot.CandidateHashes = slices.Clone(snapshot.CandidateHashes)
	device.snapshot = snapshot
	return nil
}

func (device *Device) SetFaults(faults Faults) {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.faults = faults
}

func (device *Device) Restart() {
	device.mu.Lock()
	defer device.mu.Unlock()
	device.snapshot.Epoch++
	device.snapshot.Sequence += 2
	device.ackStatus = StatusNone
	device.ackSeen = false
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
	if address != CommandStart || len(values) != int(CommandRegisters) {
		return modbustcp.ErrIllegalAddress
	}
	if values[17] != 1 {
		return modbustcp.ErrIllegalValue
	}
	epoch := decode64(values[0:4])
	sequence := decode64(values[4:8])
	effect := decode64(values[8:12])
	payload := decode64(values[12:16])
	kind := CommandKind(values[16])
	if epoch == 0 || sequence == 0 || effect == 0 || payload == 0 || kind < HandoffToXray || kind > DP2Hold {
		return modbustcp.ErrIllegalValue
	}

	device.mu.Lock()
	defer device.mu.Unlock()
	if !device.connected {
		return modbustcp.ErrDisconnected
	}
	device.ackEpoch = epoch
	device.ackSequence = sequence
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
		device.ackStatus = StatusAccepted
		if kind == DP2Release {
			device.snapshot.Confirmation = ReleasedHandoffConfirmed
		} else if kind == DP2Inspection {
			device.snapshot.Confirmation = CustomsInspectionConfirmed
		} else if kind == DP2Hold {
			device.snapshot.Confirmation = CustomsHoldConfirmed
		}
		device.snapshot.Sequence += 2
	}
	if device.faults.ResponseLoss {
		device.faults.ResponseLoss = false
		return modbustcp.ErrDisconnected
	}
	return nil
}

func (device *Device) ReadInputRegisters(address, quantity uint16, _ string) ([]uint16, error) {
	device.mu.Lock()
	defer device.mu.Unlock()
	if !device.connected {
		return nil, modbustcp.ErrDisconnected
	}
	switch {
	case address == AckStart && quantity == AckRegisters:
		result := make([]uint16, AckRegisters)
		encode64(result[0:4], device.ackEpoch)
		encode64(result[4:8], device.ackSequence)
		result[8] = uint16(device.ackStatus)
		if device.ackSeen {
			result[9] = 1
		}
		return result, nil
	case address == SnapshotStart && quantity == SnapshotRegisters:
		return device.snapshotRegisters(), nil
	default:
		return nil, modbustcp.ErrIllegalAddress
	}
}

func (device *Device) snapshotRegisters() []uint16 {
	result := make([]uint16, SnapshotRegisters)
	encode64(result[0:4], device.snapshot.Epoch)
	encode64(result[4:8], device.snapshot.Sequence)
	encode64(result[8:12], device.snapshot.SourceRevision)
	result[12] = device.snapshot.FreshnessMS
	count := len(device.snapshot.CandidateHashes)
	if count > MaxCandidates {
		count = MaxCandidates
	}
	result[13] = uint16(count)
	if device.snapshot.CandidateOverflow {
		result[14] = 1
	}
	for index := 0; index < count; index++ {
		encode64(result[15+index*4:19+index*4], device.snapshot.CandidateHashes[index])
	}
	if device.snapshot.UpstreamBoundary {
		result[31] |= 1
	}
	if device.snapshot.DownstreamBoundary {
		result[31] |= 2
	}
	result[32] = device.snapshot.DP2OccupancyCount
	if device.snapshot.DP2OccupancyCoherent {
		result[31] |= 4
	}
	result[33] = uint16(device.snapshot.Confirmation)
	// The v2 adapter performs two reads of the four-register header around this
	// bounded block. A torn fault changes the sequence after this read.
	if device.faults.TornSnapshot {
		device.snapshot.Sequence += 2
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
