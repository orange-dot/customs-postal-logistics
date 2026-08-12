package integratedline

import (
	"errors"
	"slices"
	"testing"

	"customs-postal-logistics/simulator/internal/modbustcp"
)

func TestOwnerEpochFencingAndIdempotency(t *testing.T) {
	device := New()
	command := commandBlock(7, 1, 11, 21, DP2Release)
	if err := device.WriteHoldingRegisters(CommandStart, command, "first"); err != nil {
		t.Fatal(err)
	}
	ack, err := device.ReadInputRegisters(AckStart, AckRegisters, "ack")
	if err != nil || CommandStatus(ack[8]) != StatusAccepted || ack[9] != 1 {
		t.Fatalf("ack=%v err=%v", ack, err)
	}
	if err := device.WriteHoldingRegisters(CommandStart, command, "duplicate"); err != nil {
		t.Fatal(err)
	}
	stale := commandBlock(6, 2, 12, 22, DP2Hold)
	if err := device.WriteHoldingRegisters(CommandStart, stale, "stale"); err != nil {
		t.Fatal(err)
	}
	ack, _ = device.ReadInputRegisters(AckStart, AckRegisters, "ack-stale")
	if CommandStatus(ack[8]) != StatusStaleEpoch {
		t.Fatalf("stale owner status=%d", ack[8])
	}
}

func TestSnapshotOverflowAndTornHeaderStayExplicit(t *testing.T) {
	device := New()
	if err := device.SetSnapshot(Snapshot{
		Epoch: 2, Sequence: 4, SourceRevision: 9, FreshnessMS: 10,
		CandidateHashes: []uint64{1, 2, 3, 4, 5}, CandidateOverflow: true,
		DP2OccupancyCount: 2, DP2OccupancyCoherent: false,
	}); err != nil {
		t.Fatal(err)
	}
	registers, err := device.ReadInputRegisters(SnapshotStart, SnapshotRegisters, "snapshot")
	if err != nil {
		t.Fatal(err)
	}
	if registers[13] != MaxCandidates || registers[14] != 1 || registers[31]&4 != 0 {
		t.Fatalf("snapshot did not expose overflow/incoherence: %v", registers)
	}
	device.SetFaults(Faults{TornSnapshot: true})
	first, _ := device.ReadInputRegisters(SnapshotStart, SnapshotRegisters, "first")
	second, _ := device.ReadInputRegisters(SnapshotStart, SnapshotRegisters, "second")
	if slices.Equal(first[4:8], second[4:8]) {
		t.Fatal("torn snapshot did not change its sequence")
	}
}

func TestResponseLossLeavesStatusReadableAndNoBlindFailure(t *testing.T) {
	device := New()
	device.SetFaults(Faults{ResponseLoss: true})
	err := device.WriteHoldingRegisters(CommandStart, commandBlock(3, 4, 5, 6, DP2Inspection), "uncertain")
	if !errors.Is(err, modbustcp.ErrDisconnected) {
		t.Fatalf("response loss err=%v", err)
	}
	ack, err := device.ReadInputRegisters(AckStart, AckRegisters, "readback")
	if err != nil || CommandStatus(ack[8]) != StatusAccepted || ack[9] != 1 {
		t.Fatalf("readback ack=%v err=%v", ack, err)
	}
}

func commandBlock(epoch, sequence, effect, payload uint64, kind CommandKind) []uint16 {
	values := make([]uint16, CommandRegisters)
	encode64(values[0:4], epoch)
	encode64(values[4:8], sequence)
	encode64(values[8:12], effect)
	encode64(values[12:16], payload)
	values[16] = uint16(kind)
	values[17] = 1
	return values
}
