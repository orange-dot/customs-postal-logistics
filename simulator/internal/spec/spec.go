package spec

import (
	"encoding/json"
	"fmt"
	"io"
	"math"
	"os"
	"slices"
)

const (
	ProfileID    = "synthetic-conveyor-v1"
	ModelVersion = "plant-v1"
)

var knownInvariantNames = []string{
	"item_reaches_expected_exit",
	"required_sensor_edges_observed",
	"physical_exit_after_sensor_edges",
	"delayed_actuation_observed",
	"safety_stop_dominates_commands",
	"rejected_write_has_no_effect",
	"stuck_sensor_is_attributed",
	"watchdog_safe_stop",
	"connection_loss_recorded",
	"stale_quality_explicit",
	"restart_preserves_physical_state",
}

type Profile struct {
	SchemaVersion string   `json:"schemaVersion"`
	ProfileID     string   `json:"profileId"`
	UnitID        uint8    `json:"unitId"`
	WatchdogMS    int64    `json:"watchdogMs"`
	TickMS        int64    `json:"tickMs"`
	Topology      Topology `json:"topology"`
	Signals       []Signal `json:"signals"`
}

type Topology struct {
	LineLengthMM float64  `json:"lineLengthMm"`
	Zones        []Zone   `json:"zones"`
	Sensors      []Sensor `json:"sensors"`
}

type Zone struct {
	ID      string  `json:"id"`
	StartMM float64 `json:"startMm"`
	EndMM   float64 `json:"endMm"`
}

type Sensor struct {
	ID         string  `json:"id"`
	PositionMM float64 `json:"positionMm"`
}

type Signal struct {
	Name      string `json:"name"`
	Table     string `json:"table"`
	Address   uint16 `json:"address"`
	Type      string `json:"type"`
	Direction string `json:"direction"`
}

type Scenario struct {
	ScenarioID          string   `json:"scenarioId"`
	SchemaVersion       string   `json:"schemaVersion"`
	Description         string   `json:"description"`
	Seed                uint64   `json:"seed"`
	ProfileID           string   `json:"profileId"`
	ClockMode           string   `json:"clockMode"`
	MaxSimulationTimeMS int64    `json:"maxSimulationTimeMs"`
	Actions             []Action `json:"actions"`
	ExpectedInvariants  []string `json:"expectedInvariants"`
}

type Action struct {
	AtMS        int64   `json:"atMs"`
	Kind        string  `json:"kind"`
	Target      string  `json:"target,omitempty"`
	BoolValue   *bool   `json:"boolValue,omitempty"`
	UintValue   *uint16 `json:"uintValue,omitempty"`
	ExpectError bool    `json:"expectError,omitempty"`
	Item        *Item   `json:"item,omitempty"`
	Fault       *Fault  `json:"fault,omitempty"`
}

type Item struct {
	ID                  string  `json:"id"`
	LengthMM            float64 `json:"lengthMm"`
	VelocityMMPerSecond float64 `json:"velocityMmPerSecond"`
	ExpectedExit        string  `json:"expectedExit"`
}

type Fault struct {
	Kind      string `json:"kind"`
	Target    string `json:"target,omitempty"`
	Active    *bool  `json:"active"`
	DelayMS   int64  `json:"delayMs,omitempty"`
	BoolValue *bool  `json:"boolValue,omitempty"`
}

func LoadProfile(path string) (Profile, error) {
	var profile Profile
	if err := decodeFile(path, &profile); err != nil {
		return Profile{}, err
	}
	if err := profile.Validate(); err != nil {
		return Profile{}, fmt.Errorf("profile %s: %w", path, err)
	}
	return profile, nil
}

func LoadScenario(path string) (Scenario, error) {
	var scenario Scenario
	if err := decodeFile(path, &scenario); err != nil {
		return Scenario{}, err
	}
	if err := scenario.Validate(); err != nil {
		return Scenario{}, fmt.Errorf("scenario %s: %w", path, err)
	}
	return scenario, nil
}

func decodeFile(path string, destination any) error {
	file, err := os.Open(path)
	if err != nil {
		return err
	}
	defer file.Close()
	return decode(file, destination)
}

func decode(source io.Reader, destination any) error {
	decoder := json.NewDecoder(source)
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(destination); err != nil {
		return err
	}
	if err := decoder.Decode(&struct{}{}); err != io.EOF {
		if err == nil {
			return fmt.Errorf("more than one JSON value")
		}
		return err
	}
	return nil
}

func (profile Profile) Validate() error {
	if profile.SchemaVersion != "1" || profile.ProfileID != ProfileID {
		return fmt.Errorf("unsupported schema/profile %q/%q", profile.SchemaVersion, profile.ProfileID)
	}
	if profile.UnitID != 1 || profile.WatchdogMS != 500 || profile.TickMS != 10 {
		return fmt.Errorf("unitId, watchdogMs, and tickMs do not match profile version 1")
	}
	expectedZones := []Zone{
		{ID: "induction", StartMM: 0, EndMM: 1_000},
		{ID: "transfer", StartMM: 1_000, EndMM: 2_000},
		{ID: "decision", StartMM: 2_000, EndMM: 3_000},
	}
	expectedSensors := []Sensor{
		{ID: "entry", PositionMM: 100},
		{ID: "tracking", PositionMM: 1_500},
		{ID: "exit", PositionMM: 2_900},
	}
	if profile.Topology.LineLengthMM != 3_000 ||
		!slices.Equal(profile.Topology.Zones, expectedZones) ||
		!slices.Equal(profile.Topology.Sensors, expectedSensors) {
		return fmt.Errorf("topology does not match profile version 1")
	}

	expected := map[string]Signal{
		"motor_run_request":           {Name: "motor_run_request", Table: "coil", Address: 0, Type: "bool", Direction: "command"},
		"diverter_exception_request":  {Name: "diverter_exception_request", Table: "coil", Address: 1, Type: "bool", Direction: "command"},
		"entry_sensor":                {Name: "entry_sensor", Table: "discrete_input", Address: 0, Type: "bool", Direction: "observation"},
		"tracking_sensor":             {Name: "tracking_sensor", Table: "discrete_input", Address: 1, Type: "bool", Direction: "observation"},
		"exit_sensor":                 {Name: "exit_sensor", Table: "discrete_input", Address: 2, Type: "bool", Direction: "observation"},
		"motor_running_feedback":      {Name: "motor_running_feedback", Table: "discrete_input", Address: 3, Type: "bool", Direction: "observation"},
		"diverter_exception_feedback": {Name: "diverter_exception_feedback", Table: "discrete_input", Address: 4, Type: "bool", Direction: "observation"},
		"emergency_stop_active":       {Name: "emergency_stop_active", Table: "discrete_input", Address: 5, Type: "bool", Direction: "observation"},
		"jam_active":                  {Name: "jam_active", Table: "discrete_input", Address: 6, Type: "bool", Direction: "observation"},
		"observation_quality":         {Name: "observation_quality", Table: "input_register", Address: 0, Type: "uint16", Direction: "observation"},
		"connection_epoch":            {Name: "connection_epoch", Table: "input_register", Address: 1, Type: "uint16", Direction: "observation"},
		"restart_count":               {Name: "restart_count", Table: "input_register", Address: 2, Type: "uint16", Direction: "observation"},
		"watchdog_heartbeat":          {Name: "watchdog_heartbeat", Table: "holding_register", Address: 0, Type: "uint16", Direction: "command"},
	}
	seen := make(map[string]struct{}, len(expected))
	addresses := make(map[string]struct{})
	for _, signal := range profile.Signals {
		expectedSignal, ok := expected[signal.Name]
		if !ok {
			return fmt.Errorf("unknown semantic signal %q", signal.Name)
		}
		if _, duplicate := seen[signal.Name]; duplicate {
			return fmt.Errorf("duplicate semantic signal %q", signal.Name)
		}
		seen[signal.Name] = struct{}{}
		if signal != expectedSignal {
			return fmt.Errorf("signal %q does not match the synthetic profile contract", signal.Name)
		}
		key := fmt.Sprintf("%s:%d", signal.Table, signal.Address)
		if _, exists := addresses[key]; exists {
			return fmt.Errorf("duplicate field address %s", key)
		}
		addresses[key] = struct{}{}
	}
	for name := range expected {
		if _, present := seen[name]; !present {
			return fmt.Errorf("missing signal %q", name)
		}
	}
	return nil
}

func (scenario Scenario) Validate() error {
	if scenario.SchemaVersion != "1" || scenario.ProfileID != ProfileID {
		return fmt.Errorf("unsupported schema/profile %q/%q", scenario.SchemaVersion, scenario.ProfileID)
	}
	if !validScenarioID(scenario.ScenarioID) {
		return fmt.Errorf("scenarioId must use PLANT-NNN")
	}
	if scenario.Description == "" || len(scenario.Description) > 500 {
		return fmt.Errorf("description is required and must not exceed 500 bytes")
	}
	if scenario.ClockMode != "virtual" && scenario.ClockMode != "wall" {
		return fmt.Errorf("clockMode must be virtual or wall")
	}
	if scenario.MaxSimulationTimeMS < 1 || scenario.MaxSimulationTimeMS > 60_000 {
		return fmt.Errorf("maxSimulationTimeMs is out of bounds")
	}
	if len(scenario.Actions) == 0 || len(scenario.Actions) > 256 || len(scenario.ExpectedInvariants) == 0 || len(scenario.ExpectedInvariants) > len(knownInvariantNames) {
		return fmt.Errorf("actions and expectedInvariants are required")
	}
	seenInvariants := make(map[string]struct{})
	for _, invariant := range scenario.ExpectedInvariants {
		if !slices.Contains(knownInvariantNames, invariant) {
			return fmt.Errorf("unknown invariant %q", invariant)
		}
		if _, exists := seenInvariants[invariant]; exists {
			return fmt.Errorf("duplicate invariant %q", invariant)
		}
		seenInvariants[invariant] = struct{}{}
	}
	var previous int64
	for index, action := range scenario.Actions {
		if action.AtMS < previous || action.AtMS > scenario.MaxSimulationTimeMS {
			return fmt.Errorf("action %d is out of order or bounds", index)
		}
		if err := action.Validate(); err != nil {
			return fmt.Errorf("action %d: %w", index, err)
		}
		previous = action.AtMS
	}
	return nil
}

func (action Action) Validate() error {
	switch action.Kind {
	case "inject_item":
		if action.Target != "" || action.BoolValue != nil || action.UintValue != nil || action.Fault != nil || action.ExpectError {
			return fmt.Errorf("inject_item has unexpected payload")
		}
		if action.Item == nil || action.Item.ID == "" || len(action.Item.ID) > 64 ||
			!finitePositive(action.Item.LengthMM, 1_000) ||
			!finitePositive(action.Item.VelocityMMPerSecond, 5_000) {
			return fmt.Errorf("bounded item is required")
		}
		if action.Item.ExpectedExit != "normal" && action.Item.ExpectedExit != "exception" {
			return fmt.Errorf("item expectedExit must be normal or exception")
		}
	case "inject_fault":
		if action.Target != "" || action.BoolValue != nil || action.UintValue != nil || action.Item != nil || action.ExpectError {
			return fmt.Errorf("inject_fault has unexpected payload")
		}
		if action.Fault == nil {
			return fmt.Errorf("typed fault and active value are required")
		}
		if err := action.Fault.Validate(); err != nil {
			return err
		}
	case "set_emergency_stop", "set_connection_state":
		if action.Target != "" || action.BoolValue == nil || action.UintValue != nil || action.Item != nil || action.Fault != nil || action.ExpectError {
			return fmt.Errorf("boolValue is required")
		}
	case "restart_plant":
		if action.Target != "" || action.BoolValue != nil || action.UintValue != nil || action.Item != nil || action.Fault != nil || action.ExpectError {
			return fmt.Errorf("restart_plant takes no payload")
		}
	case "write_coil":
		if action.BoolValue == nil || action.UintValue != nil || action.Item != nil || action.Fault != nil ||
			(action.Target != "motor_run_request" && action.Target != "diverter_exception_request") {
			return fmt.Errorf("known coil target and boolValue are required")
		}
	case "write_register":
		if action.BoolValue != nil || action.UintValue == nil || action.Item != nil || action.Fault != nil || action.Target != "watchdog_heartbeat" {
			return fmt.Errorf("watchdog target and uintValue are required")
		}
	case "read_discrete_inputs":
		if action.Target != "all_discrete_inputs" || action.BoolValue != nil || action.UintValue != nil || action.Item != nil || action.Fault != nil || action.ExpectError {
			return fmt.Errorf("unknown discrete-input read target")
		}
	case "read_input_registers":
		if action.Target != "status_registers" || action.BoolValue != nil || action.UintValue != nil || action.Item != nil || action.Fault != nil || action.ExpectError {
			return fmt.Errorf("unknown input-register read target")
		}
	default:
		return fmt.Errorf("unknown action kind %q", action.Kind)
	}
	return nil
}

func finitePositive(value, maximum float64) bool {
	return value > 0 && value <= maximum && !math.IsNaN(value) && !math.IsInf(value, 0)
}

func (fault Fault) Validate() error {
	if fault.Active == nil {
		return fmt.Errorf("fault active value is required")
	}
	active := *fault.Active
	switch fault.Kind {
	case "jam", "stale_read":
		if fault.Target != "" || fault.DelayMS != 0 || fault.BoolValue != nil {
			return fmt.Errorf("fault %q has unexpected payload", fault.Kind)
		}
	case "stuck_sensor":
		if !slices.Contains([]string{"entry", "tracking", "exit"}, fault.Target) || fault.DelayMS != 0 || (active && fault.BoolValue == nil) || (!active && fault.BoolValue != nil) {
			return fmt.Errorf("stuck_sensor requires a known sensor and an active forced value")
		}
	case "delayed_actuation":
		if !slices.Contains([]string{"motor_run_request", "diverter_exception_request"}, fault.Target) || fault.BoolValue != nil || (active && (fault.DelayMS < 1 || fault.DelayMS > 5_000)) || (!active && fault.DelayMS != 0) {
			return fmt.Errorf("delayed_actuation requires a known target and bounded active delay")
		}
	case "rejected_write":
		if !slices.Contains([]string{"motor_run_request", "diverter_exception_request", "watchdog_heartbeat"}, fault.Target) || fault.DelayMS != 0 || fault.BoolValue != nil {
			return fmt.Errorf("rejected_write requires a known field target")
		}
	default:
		return fmt.Errorf("unknown fault kind %q", fault.Kind)
	}
	return nil
}

func validScenarioID(id string) bool {
	if len(id) != len("PLANT-000") || id[:6] != "PLANT-" {
		return false
	}
	for _, digit := range id[6:] {
		if digit < '0' || digit > '9' {
			return false
		}
	}
	return true
}

func (profile Profile) Signal(name string) (Signal, bool) {
	for _, signal := range profile.Signals {
		if signal.Name == name {
			return signal, true
		}
	}
	return Signal{}, false
}
