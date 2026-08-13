package integratedlinev3

import "testing"

func TestPostalRouteAndFaultReadback(t *testing.T) {
	device := New()
	device.SetPostalOccupancy(1)
	if err := device.WriteHoldingRegisters(CommandStart, command(4, 1, 10, 20, PostalPlannedRoute, 7), "test"); err != nil {
		t.Fatal(err)
	}
	ack, err := device.ReadInputRegisters(AckStart, AckRegisters, "test")
	if err != nil || CommandStatus(ack[17]) != StatusAccepted || ack[16] != 7 {
		t.Fatalf("ack=%v err=%v", ack, err)
	}
	snapshot, err := device.ReadInputRegisters(SnapshotStart, SnapshotRegisters, "test")
	if err != nil || snapshot[42] != 1 || snapshot[43] != 7 || snapshot[44]&1 == 0 {
		t.Fatalf("snapshot=%v err=%v", snapshot, err)
	}
	device.SetFaults(Faults{WrongRoute: true})
	if err := device.WriteHoldingRegisters(CommandStart, command(4, 2, 11, 21, PostalExceptionRoute, 63), "test"); err != nil {
		t.Fatal(err)
	}
	snapshot, err = device.ReadInputRegisters(SnapshotStart, SnapshotRegisters, "test")
	if err != nil || snapshot[44]&2 == 0 || snapshot[44]&4 == 0 {
		t.Fatalf("fault snapshot=%v err=%v", snapshot, err)
	}
}

func TestStaleOwnerSurvivesRestart(t *testing.T) {
	device := New()
	if err := device.WriteHoldingRegisters(CommandStart, command(9, 1, 10, 20, PostalPlannedRoute, 7), "test"); err != nil {
		t.Fatal(err)
	}
	device.Restart()
	if err := device.WriteHoldingRegisters(CommandStart, command(8, 2, 11, 21, PostalPlannedRoute, 7), "test"); err != nil {
		t.Fatal(err)
	}
	ack, err := device.ReadInputRegisters(AckStart, AckRegisters, "test")
	if err != nil || CommandStatus(ack[17]) != StatusStaleEpoch {
		t.Fatalf("stale ack=%v err=%v", ack, err)
	}
}

func TestV2PrefixAndCommandsRemainCompatible(t *testing.T) {
	device := New()
	values := make([]uint16, V2CommandRegisters)
	encode64(values[0:4], 3)
	encode64(values[4:8], 1)
	encode64(values[8:12], 10)
	encode64(values[12:16], 20)
	values[16] = uint16(DP2Release)
	values[17] = 1
	if err := device.WriteHoldingRegisters(CommandStart, values, "v2-client"); err != nil {
		t.Fatal(err)
	}
	ack, err := device.ReadInputRegisters(AckStart, V2AckRegisters, "v2-client")
	if err != nil || CommandStatus(ack[8]) != StatusAccepted || ack[9] != 1 {
		t.Fatalf("v2 ack=%v err=%v", ack, err)
	}
	prefix, err := device.ReadInputRegisters(SnapshotStart, V2PrefixRegisters, "v2-client")
	if err != nil || len(prefix) != V2PrefixRegisters || prefix[31]&4 == 0 {
		t.Fatalf("v2 prefix=%v err=%v", prefix, err)
	}
}

func command(epoch, sequence, effect, payload uint64, kind CommandKind, port uint16) []uint16 {
	values := make([]uint16, CommandRegisters)
	encode64(values[0:4], epoch)
	encode64(values[4:8], sequence)
	encode64(values[8:12], effect)
	encode64(values[12:16], payload)
	values[16] = uint16(kind)
	values[17] = port
	if kind == PostalExceptionRoute {
		values[18] = 1
	}
	values[19] = 1
	return values
}
