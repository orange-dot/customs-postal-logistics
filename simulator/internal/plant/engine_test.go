package plant

import (
	"go/ast"
	"go/parser"
	"go/token"
	"path/filepath"
	"slices"
	"testing"

	"customs-postal-logistics/simulator/internal/spec"
)

func TestPlantCoreDoesNotReadWallClock(t *testing.T) {
	files, err := filepath.Glob("*.go")
	if err != nil {
		t.Fatal(err)
	}
	for _, file := range files {
		if filepath.Ext(file) != ".go" || filepath.Base(file) == "engine_test.go" {
			continue
		}
		syntax, err := parser.ParseFile(token.NewFileSet(), file, nil, 0)
		if err != nil {
			t.Fatal(err)
		}
		ast.Inspect(syntax, func(node ast.Node) bool {
			selector, ok := node.(*ast.SelectorExpr)
			if !ok {
				return true
			}
			identifier, ok := selector.X.(*ast.Ident)
			if ok && identifier.Name == "time" {
				t.Errorf("%s uses wall-clock selector time.%s", file, selector.Sel.Name)
			}
			return true
		})
	}
}

func TestDeterministicNormalTransit(t *testing.T) {
	first := runTransit(t)
	second := runTransit(t)
	if !slices.Equal(first, second) {
		t.Fatalf("event kinds differ:\n%v\n%v", first, second)
	}
	if !slices.Contains(first, "item_exited") {
		t.Fatal("transit did not produce a physical exit")
	}
}

func TestWatchdogAndEmergencyStopDominateMotor(t *testing.T) {
	profile := loadProfile(t)
	engine := New(profile, nil)
	if err := engine.WriteCoil(0, true, "start"); err != nil {
		t.Fatal(err)
	}
	engine.SetEmergencyStop(true, "estop")
	if engine.Snapshot().MotorActual {
		t.Fatal("motor remained active during emergency stop")
	}
	engine.SetEmergencyStop(false, "reset")
	if err := engine.WriteCoil(0, true, "restart"); err != nil {
		t.Fatal(err)
	}
	if err := engine.Advance(profile.WatchdogMS, "advance"); err != nil {
		t.Fatal(err)
	}
	if engine.Snapshot().MotorActual {
		t.Fatal("motor remained active after watchdog expiry")
	}
}

func TestRestartPreservesItemsAndMakesQualityUnknown(t *testing.T) {
	engine := New(loadProfile(t), nil)
	item := spec.Item{ID: "one", LengthMM: 200, VelocityMMPerSecond: 1000, ExpectedExit: "normal"}
	if err := engine.InjectItem(item, "inject"); err != nil {
		t.Fatal(err)
	}
	if err := engine.WriteCoil(0, true, "start"); err != nil {
		t.Fatal(err)
	}
	if err := engine.Advance(100, "advance"); err != nil {
		t.Fatal(err)
	}
	before := engine.Snapshot().Items["one"]
	engine.Restart("restart")
	after := engine.Snapshot()
	if after.Items["one"] != before {
		t.Fatalf("item moved across restart: before %v after %v", before, after.Items["one"])
	}
	if after.Quality != "unknown" || after.MotorActual {
		t.Fatalf("restart state = %+v", after)
	}
}

func TestStaleReadIsExplicit(t *testing.T) {
	engine := New(loadProfile(t), nil)
	active := true
	if err := engine.InjectFault(spec.Fault{Kind: "stale_read", Active: &active}, "fault"); err != nil {
		t.Fatal(err)
	}
	registers, err := engine.ReadInputRegisters(0, 1, "read")
	if err != nil {
		t.Fatal(err)
	}
	if registers[0] != 2 {
		t.Fatalf("quality code = %d, want stale (2)", registers[0])
	}
}

func TestReconnectRequiresFreshObservation(t *testing.T) {
	engine := New(loadProfile(t), nil)
	engine.SetConnection(false, "disconnect")
	engine.SetConnection(true, "reconnect")
	first, err := engine.ReadInputRegisters(0, 1, "first-read")
	if err != nil {
		t.Fatal(err)
	}
	second, err := engine.ReadInputRegisters(0, 1, "second-read")
	if err != nil {
		t.Fatal(err)
	}
	if first[0] != 3 || second[0] != 1 {
		t.Fatalf("quality sequence = %v then %v, want unknown then fresh", first, second)
	}
}

func TestRejectedWriteDoesNotChangeRequestedState(t *testing.T) {
	engine := New(loadProfile(t), nil)
	active := true
	if err := engine.InjectFault(spec.Fault{Kind: "rejected_write", Target: "motor_run_request", Active: &active}, "fault"); err != nil {
		t.Fatal(err)
	}
	if err := engine.WriteCoil(0, true, "write"); err != ErrWriteRejected {
		t.Fatalf("error = %v, want ErrWriteRejected", err)
	}
	state := engine.Snapshot()
	if state.MotorRequested || state.MotorActual {
		t.Fatalf("rejected write changed state: %+v", state)
	}
}

func TestDelayedMotorCannotStartAfterWatchdog(t *testing.T) {
	engine := New(loadProfile(t), nil)
	active := true
	if err := engine.InjectFault(spec.Fault{
		Kind: "delayed_actuation", Target: "motor_run_request", Active: &active, DelayMS: 600,
	}, "delay"); err != nil {
		t.Fatal(err)
	}
	if err := engine.WriteCoil(0, true, "start"); err != nil {
		t.Fatal(err)
	}
	if err := engine.Advance(700, "advance"); err != nil {
		t.Fatal(err)
	}
	state := engine.Snapshot()
	if state.MotorRequested || state.MotorActual {
		t.Fatalf("superseded delayed command restarted motor: %+v", state)
	}
}

func TestZoneOccupancyAndCollisionRisk(t *testing.T) {
	var kinds []string
	engine := New(loadProfile(t), func(event Event) { kinds = append(kinds, event.Kind) })
	first := spec.Item{ID: "first", LengthMM: 200, VelocityMMPerSecond: 500, ExpectedExit: "normal"}
	second := spec.Item{ID: "second", LengthMM: 200, VelocityMMPerSecond: 2_000, ExpectedExit: "normal"}
	if err := engine.InjectItem(first, "first"); err != nil {
		t.Fatal(err)
	}
	if got := engine.Snapshot().ZoneOccupancy["induction"]; !slices.Equal(got, []string{"first"}) {
		t.Fatalf("induction occupancy = %v", got)
	}
	if err := engine.WriteCoil(0, true, "start"); err != nil {
		t.Fatal(err)
	}
	if err := engine.Advance(450, "separate"); err != nil {
		t.Fatal(err)
	}
	if err := engine.InjectItem(second, "second"); err != nil {
		t.Fatal(err)
	}
	if err := engine.WriteHoldingRegister(0, 1, "heartbeat"); err != nil {
		t.Fatal(err)
	}
	if err := engine.Advance(100, "collision"); err != nil {
		t.Fatal(err)
	}
	state := engine.Snapshot()
	if !state.Jam || state.MotorActual || !slices.Contains(kinds, "collision_risk") {
		t.Fatalf("collision did not enter a safe jam state: state=%+v events=%v", state, kinds)
	}
}

func runTransit(t *testing.T) []string {
	t.Helper()
	var kinds []string
	engine := New(loadProfile(t), func(event Event) { kinds = append(kinds, event.Kind) })
	item := spec.Item{ID: "one", LengthMM: 200, VelocityMMPerSecond: 1000, ExpectedExit: "normal"}
	if err := engine.InjectItem(item, "inject"); err != nil {
		t.Fatal(err)
	}
	if err := engine.WriteCoil(0, true, "start"); err != nil {
		t.Fatal(err)
	}
	for index := uint16(1); index <= 8; index++ {
		if err := engine.Advance(400, "advance"); err != nil {
			t.Fatal(err)
		}
		if err := engine.WriteHoldingRegister(0, index, "heartbeat"); err != nil {
			t.Fatal(err)
		}
	}
	return kinds
}

func loadProfile(t *testing.T) spec.Profile {
	t.Helper()
	path, err := filepath.Abs(filepath.Join("..", "..", "..", "contracts", "simulation", "synthetic-conveyor-v1.json"))
	if err != nil {
		t.Fatal(err)
	}
	profile, err := spec.LoadProfile(path)
	if err != nil {
		t.Fatal(err)
	}
	return profile
}
