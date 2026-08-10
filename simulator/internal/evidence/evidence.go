package evidence

import (
	"bufio"
	"bytes"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"time"

	"customs-postal-logistics/simulator/internal/plant"
	"customs-postal-logistics/simulator/internal/spec"
)

var virtualEpoch = time.Date(2000, 1, 1, 0, 0, 0, 0, time.UTC)

var knownEventKinds = []string{
	"actuator_changed",
	"collision_risk",
	"command_requested",
	"connection_state_changed",
	"delayed_actuation_scheduled",
	"emergency_stop_changed",
	"fault_changed",
	"field_observed",
	"item_exited",
	"item_injected",
	"plant_restarted",
	"protocol_result",
	"safety_stop",
	"sensor_edge",
	"stale_read_returned",
	"time_advanced",
	"watchdog_expired",
	"write_rejected",
}

const (
	evidenceDirectoryMode = 0o755
	evidenceFileMode      = 0o644
)

type Writer struct {
	mu sync.Mutex

	directory   string
	runID       string
	scenario    spec.Scenario
	clockMode   string
	lane        string
	startedAt   time.Time
	timeline    *os.File
	sequence    uint64
	events      []TimelineEvent
	finalized   bool
	recordErr   error
	finalizeErr error
}

type TimelineEvent struct {
	SimulationRunID  string         `json:"simulationRunId"`
	Sequence         uint64         `json:"sequence"`
	SimulationTimeMS int64          `json:"simulationTimeMs"`
	SourceTime       string         `json:"sourceTime"`
	ReceivedTime     string         `json:"receivedTime"`
	Component        string         `json:"component"`
	Kind             string         `json:"kind"`
	CorrelationID    string         `json:"correlationId"`
	ModelVersion     string         `json:"modelVersion"`
	ProfileVersion   string         `json:"profileVersion"`
	Payload          map[string]any `json:"payload"`
}

type Manifest struct {
	SimulationRunID    string            `json:"simulationRunId"`
	ScenarioID         string            `json:"scenarioId"`
	ScenarioVersion    string            `json:"scenarioVersion"`
	ProfileID          string            `json:"profileId"`
	ModelVersion       string            `json:"modelVersion"`
	Seed               uint64            `json:"seed"`
	ExecutionProfile   string            `json:"executionProfile"`
	ClockMode          string            `json:"clockMode"`
	EvidenceLane       string            `json:"evidenceLane"`
	StartedAt          string            `json:"startedAt"`
	Build              map[string]string `json:"build"`
	ExperimentBoundary map[string]any    `json:"experimentBoundary"`
	ExpectedArtifacts  []string          `json:"expectedArtifacts"`
}

type Verdict struct {
	Name              string   `json:"name"`
	Status            string   `json:"status"`
	EvidenceSequences []uint64 `json:"evidenceSequences"`
	Detail            string   `json:"detail"`
}

type VerdictFile struct {
	SimulationRunID string    `json:"simulationRunId"`
	Verdicts        []Verdict `json:"verdicts"`
}

func NewWriter(directory, runID string, scenario spec.Scenario, profile spec.Profile, lane, goVersion string) (*Writer, error) {
	if runID == "" {
		return nil, fmt.Errorf("run ID is required")
	}
	if err := os.MkdirAll(filepath.Join(directory, "logs"), evidenceDirectoryMode); err != nil {
		return nil, err
	}
	started := time.Now().UTC()
	if scenario.ClockMode == "virtual" {
		started = virtualEpoch
	}
	writer := &Writer{
		directory: directory, runID: runID, scenario: scenario,
		clockMode: scenario.ClockMode, lane: lane, startedAt: started,
	}

	manifest := Manifest{
		SimulationRunID: runID, ScenarioID: scenario.ScenarioID,
		ScenarioVersion: scenario.SchemaVersion, ProfileID: profile.ProfileID,
		ModelVersion: spec.ModelVersion, Seed: scenario.Seed,
		ExecutionProfile: "standalone-conveyor-plant", ClockMode: scenario.ClockMode,
		EvidenceLane: lane, StartedAt: started.Format(time.RFC3339Nano),
		Build: map[string]string{"go": goVersion, "simulator": spec.ModelVersion},
		ExperimentBoundary: map[string]any{
			"systemUnderTest": "standalone Conveyor Plant Simulator and synthetic Modbus TCP server",
			"claimed":         []string{"synthetic field-I/O semantics", "deterministic plant physics", "selected Modbus TCP behavior", "simulator evidence completeness"},
			"notClaimed":      []string{"Center Runtime behavior", "production equipment compatibility", "customs or postal authority", "hardware safety certification"},
		},
		ExpectedArtifacts: []string{
			"run-manifest.json", "resolved-scenario.json", "timeline.ndjson",
			"invariants.json", "metrics.json", "logs/", "summary.md",
		},
	}
	if err := writeJSON(filepath.Join(directory, "run-manifest.json"), manifest); err != nil {
		return nil, err
	}
	if err := writeJSON(filepath.Join(directory, "resolved-scenario.json"), scenario); err != nil {
		return nil, err
	}
	logFile, err := os.OpenFile(filepath.Join(directory, "logs", "plantd.log"), os.O_CREATE|os.O_WRONLY|os.O_TRUNC, evidenceFileMode)
	if err != nil {
		return nil, err
	}
	if _, err := fmt.Fprintf(logFile, "run=%s scenario=%s lane=%s clock=%s\n", runID, scenario.ScenarioID, lane, scenario.ClockMode); err != nil {
		_ = logFile.Close()
		return nil, err
	}
	if err := logFile.Close(); err != nil {
		return nil, err
	}
	writer.timeline, err = os.OpenFile(filepath.Join(directory, "timeline.ndjson"), os.O_CREATE|os.O_WRONLY|os.O_TRUNC, evidenceFileMode)
	if err != nil {
		return nil, err
	}
	return writer, nil
}

func (writer *Writer) Record(event plant.Event) {
	writer.mu.Lock()
	defer writer.mu.Unlock()
	if writer.finalized {
		return
	}
	if writer.recordErr != nil {
		return
	}
	if event.TimeMS < 0 || event.Component != "conveyor-plant" ||
		!slices.Contains(knownEventKinds, event.Kind) || event.CorrelationID == "" {
		writer.recordErr = fmt.Errorf("invalid evidence event kind=%q component=%q correlation=%q", event.Kind, event.Component, event.CorrelationID)
		return
	}
	writer.sequence++
	timestamp := writer.startedAt.Add(time.Duration(event.TimeMS) * time.Millisecond)
	if writer.clockMode == "wall" {
		timestamp = time.Now().UTC()
	}
	record := TimelineEvent{
		SimulationRunID: writer.runID, Sequence: writer.sequence,
		SimulationTimeMS: event.TimeMS, SourceTime: timestamp.Format(time.RFC3339Nano),
		ReceivedTime: timestamp.Format(time.RFC3339Nano), Component: event.Component,
		Kind: event.Kind, CorrelationID: event.CorrelationID,
		ModelVersion: spec.ModelVersion, ProfileVersion: spec.ProfileID,
		Payload: event.Payload,
	}
	if record.Payload == nil {
		record.Payload = map[string]any{}
	}
	writer.events = append(writer.events, record)
	data, err := json.Marshal(record)
	if err != nil {
		writer.recordErr = fmt.Errorf("marshal evidence event: %w", err)
		return
	}
	if _, err := writer.timeline.Write(append(data, '\n')); err != nil {
		writer.recordErr = fmt.Errorf("write evidence event: %w", err)
	}
}

func (writer *Writer) Finalize(state plant.State) (err error) {
	writer.mu.Lock()
	defer writer.mu.Unlock()
	if writer.finalized {
		return writer.finalizeErr
	}
	writer.finalized = true
	defer func() { writer.finalizeErr = err }()
	if closeErr := errors.Join(writer.timeline.Sync(), writer.timeline.Close(), writer.recordErr); closeErr != nil {
		return closeErr
	}

	verdicts := make([]Verdict, 0, len(writer.scenario.ExpectedInvariants))
	for _, name := range writer.scenario.ExpectedInvariants {
		verdicts = append(verdicts, evaluate(name, writer.events))
	}
	if err := writeJSON(filepath.Join(writer.directory, "invariants.json"), VerdictFile{
		SimulationRunID: writer.runID, Verdicts: verdicts,
	}); err != nil {
		return err
	}

	counts := make(map[string]int)
	for _, event := range writer.events {
		counts[event.Kind]++
	}
	metrics := map[string]any{
		"simulationRunId": writer.runID, "simulationDurationMs": state.NowMS,
		"timelineEventCount": len(writer.events), "eventCounts": counts,
		"remainingItemCount": len(state.Items), "restartCount": state.RestartCount,
	}
	if err := writeJSON(filepath.Join(writer.directory, "metrics.json"), metrics); err != nil {
		return err
	}

	passed := true
	for _, verdict := range verdicts {
		passed = passed && verdict.Status == "pass"
	}
	summary := fmt.Sprintf(`# Simulator Evidence Summary

## Intended baseline

Standalone %s conformance for the public synthetic conveyor profile. The plant,
probe, and evidence validator are under test; Center Runtime is absent.

## Latest result

- Run: %s
- Lane: %s
- Clock: %s
- Verdict: %s
- Timeline events: %d

## Remaining unknowns

Production register maps, electrical timing, real conveyor behavior, Center
Runtime sequencing, hardware safety certification, and production throughput
remain unclaimed.
`, writer.scenario.ScenarioID, writer.runID, writer.lane, writer.clockMode, map[bool]string{true: "pass", false: "fail"}[passed], len(writer.events))
	return os.WriteFile(filepath.Join(writer.directory, "summary.md"), []byte(summary), evidenceFileMode)
}

func Validate(directory string) error {
	required := []string{
		"run-manifest.json", "resolved-scenario.json", "timeline.ndjson",
		"invariants.json", "metrics.json", "summary.md",
	}
	for _, name := range required {
		info, err := os.Stat(filepath.Join(directory, name))
		if err != nil || info.IsDir() || info.Size() == 0 {
			return fmt.Errorf("required artifact %s is missing or empty", name)
		}
	}
	logs, err := filepath.Glob(filepath.Join(directory, "logs", "*"))
	if err != nil || len(logs) == 0 {
		return fmt.Errorf("component logs are missing")
	}

	var manifest Manifest
	if err := readJSON(filepath.Join(directory, "run-manifest.json"), &manifest); err != nil {
		return err
	}
	if manifest.SimulationRunID == "" || manifest.ClockMode == "" || manifest.EvidenceLane == "" {
		return fmt.Errorf("manifest provenance is incomplete")
	}
	scenario, err := spec.LoadScenario(filepath.Join(directory, "resolved-scenario.json"))
	if err != nil {
		return err
	}
	if manifest.ScenarioID != scenario.ScenarioID ||
		manifest.ScenarioVersion != scenario.SchemaVersion ||
		manifest.ProfileID != scenario.ProfileID ||
		manifest.ModelVersion != spec.ModelVersion ||
		manifest.Seed != scenario.Seed ||
		manifest.ClockMode != scenario.ClockMode {
		return fmt.Errorf("manifest provenance does not match the resolved scenario")
	}
	startedAt, err := time.Parse(time.RFC3339Nano, manifest.StartedAt)
	if err != nil {
		return fmt.Errorf("manifest startedAt: %w", err)
	}

	timeline, err := os.Open(filepath.Join(directory, "timeline.ndjson"))
	if err != nil {
		return err
	}
	defer timeline.Close()
	scanner := bufio.NewScanner(timeline)
	buffer := make([]byte, 64*1024)
	scanner.Buffer(buffer, 1024*1024)
	var sequence uint64
	var simulationTimeMS int64
	for scanner.Scan() {
		var event TimelineEvent
		if err := decodeStrictJSON(scanner.Bytes(), &event); err != nil {
			return fmt.Errorf("timeline event: %w", err)
		}
		if event.SimulationRunID != manifest.SimulationRunID ||
			event.Sequence != sequence+1 ||
			event.SimulationTimeMS < simulationTimeMS ||
			event.Component != "conveyor-plant" ||
			!slices.Contains(knownEventKinds, event.Kind) ||
			event.CorrelationID == "" ||
			event.ModelVersion != spec.ModelVersion ||
			event.ProfileVersion != spec.ProfileID ||
			event.Payload == nil {
			return fmt.Errorf("timeline attribution or ordering is invalid at sequence %d", event.Sequence)
		}
		sourceTime, sourceErr := time.Parse(time.RFC3339Nano, event.SourceTime)
		receivedTime, receivedErr := time.Parse(time.RFC3339Nano, event.ReceivedTime)
		if sourceErr != nil || receivedErr != nil {
			return fmt.Errorf("timeline timestamps are invalid at sequence %d", event.Sequence)
		}
		if manifest.ClockMode == "virtual" {
			expectedTime := startedAt.Add(time.Duration(event.SimulationTimeMS) * time.Millisecond)
			if !sourceTime.Equal(expectedTime) || !receivedTime.Equal(expectedTime) {
				return fmt.Errorf("virtual timeline timestamp is unstable at sequence %d", event.Sequence)
			}
		}
		sequence = event.Sequence
		simulationTimeMS = event.SimulationTimeMS
	}
	if err := scanner.Err(); err != nil {
		return err
	}
	if sequence == 0 {
		return fmt.Errorf("timeline is empty")
	}

	var verdicts VerdictFile
	if err := readJSON(filepath.Join(directory, "invariants.json"), &verdicts); err != nil {
		return err
	}
	if verdicts.SimulationRunID != manifest.SimulationRunID || len(verdicts.Verdicts) == 0 {
		return fmt.Errorf("invariant attribution is incomplete")
	}
	if len(verdicts.Verdicts) != len(scenario.ExpectedInvariants) {
		return fmt.Errorf("invariant verdict count does not match the resolved scenario")
	}
	expectedVerdicts := make(map[string]struct{}, len(scenario.ExpectedInvariants))
	for _, name := range scenario.ExpectedInvariants {
		expectedVerdicts[name] = struct{}{}
	}
	for _, verdict := range verdicts.Verdicts {
		if _, expected := expectedVerdicts[verdict.Name]; !expected {
			return fmt.Errorf("unexpected or duplicate invariant verdict %q", verdict.Name)
		}
		delete(expectedVerdicts, verdict.Name)
		if verdict.Status != "pass" {
			return fmt.Errorf("invariant %s is %s: %s", verdict.Name, verdict.Status, verdict.Detail)
		}
		if verdict.Detail == "" || len(verdict.EvidenceSequences) == 0 {
			return fmt.Errorf("invariant %s has no evidence references", verdict.Name)
		}
		var prior uint64
		for _, reference := range verdict.EvidenceSequences {
			if reference == 0 || reference > sequence || reference <= prior {
				return fmt.Errorf("invariant %s has an invalid evidence reference", verdict.Name)
			}
			prior = reference
		}
	}

	var metrics map[string]any
	if err := readJSON(filepath.Join(directory, "metrics.json"), &metrics); err != nil {
		return err
	}
	if metrics["simulationRunId"] != manifest.SimulationRunID {
		return fmt.Errorf("metrics run attribution does not match manifest")
	}
	if count, ok := metrics["timelineEventCount"].(float64); !ok || count != float64(sequence) {
		return fmt.Errorf("metrics timeline count does not match the timeline")
	}
	summary, err := os.ReadFile(filepath.Join(directory, "summary.md"))
	if err != nil {
		return err
	}
	for _, heading := range []string{"## Intended baseline", "## Latest result", "## Remaining unknowns"} {
		if !strings.Contains(string(summary), heading) {
			return fmt.Errorf("summary is missing %s", heading)
		}
	}
	if !strings.Contains(string(summary), "- Run: "+manifest.SimulationRunID) || !strings.Contains(string(summary), "- Verdict: pass") {
		return fmt.Errorf("summary result does not match the validated run")
	}
	return nil
}

func NormalizedTimelineDigest(directory string) (string, error) {
	file, err := os.Open(filepath.Join(directory, "timeline.ndjson"))
	if err != nil {
		return "", err
	}
	defer file.Close()
	hash := sha256.New()
	decoder := json.NewDecoder(file)
	for {
		var event TimelineEvent
		if err := decoder.Decode(&event); err != nil {
			if errors.Is(err, io.EOF) {
				break
			}
			return "", err
		}
		event.SimulationRunID = "normalized"
		event.SourceTime = ""
		event.ReceivedTime = ""
		data, err := json.Marshal(event)
		if err != nil {
			return "", err
		}
		_, _ = hash.Write(data)
		_, _ = hash.Write([]byte{'\n'})
	}
	return hex.EncodeToString(hash.Sum(nil)), nil
}

func evaluate(name string, events []TimelineEvent) Verdict {
	switch name {
	case "item_reaches_expected_exit":
		injected := make(map[string]string)
		exited := make(map[string]string)
		var sequences []uint64
		for _, event := range events {
			switch event.Kind {
			case "item_injected":
				injected[stringValue(event.Payload, "itemId")] = stringValue(event.Payload, "expectedExit")
			case "item_exited":
				exited[stringValue(event.Payload, "itemId")] = stringValue(event.Payload, "exit")
				sequences = append(sequences, event.Sequence)
			}
		}
		for id, expected := range injected {
			if exited[id] != expected {
				return failed(name, fmt.Sprintf("item %s exited %q, expected %q", id, exited[id], expected))
			}
		}
		if len(injected) == 0 {
			return failed(name, "no item was injected")
		}
		return passed(name, sequences, "every injected item reached its declared physical exit")
	case "required_sensor_edges_observed":
		seen := make(map[string]uint64)
		for _, event := range events {
			if event.Kind == "sensor_edge" && boolValue(event.Payload, "active") && !boolValue(event.Payload, "forced") {
				seen[stringValue(event.Payload, "sensor")] = event.Sequence
			}
		}
		var sequences []uint64
		for _, sensor := range []string{"entry", "tracking", "exit"} {
			if seen[sensor] == 0 {
				return failed(name, "missing physical edge for "+sensor)
			}
			sequences = append(sequences, seen[sensor])
		}
		return passed(name, sequences, "entry, tracking, and exit edges were observed")
	case "physical_exit_after_sensor_edges":
		var lastSensor, firstExit uint64
		for _, event := range events {
			if event.Kind == "sensor_edge" && boolValue(event.Payload, "active") && !boolValue(event.Payload, "forced") {
				lastSensor = max(lastSensor, event.Sequence)
			}
			if event.Kind == "item_exited" && firstExit == 0 {
				firstExit = event.Sequence
			}
		}
		if lastSensor == 0 || firstExit <= lastSensor {
			return failed(name, "physical exit did not follow the observed sensor sequence")
		}
		return passed(name, []uint64{lastSensor, firstExit}, "physical exit followed the sensor observations")
	case "delayed_actuation_observed":
		for _, scheduled := range events {
			if scheduled.Kind != "delayed_actuation_scheduled" {
				continue
			}
			for _, changed := range events {
				if changed.Kind == "actuator_changed" && changed.CorrelationID == scheduled.CorrelationID && changed.SimulationTimeMS > scheduled.SimulationTimeMS {
					return passed(name, []uint64{scheduled.Sequence, changed.Sequence}, "actuation occurred after the scheduled delay")
				}
			}
		}
		return failed(name, "no delayed actuation pair was observed")
	case "safety_stop_dominates_commands":
		jam, emergency := false, false
		seenJam, seenEmergency := false, false
		var sequences []uint64
		for _, event := range events {
			if event.Kind == "fault_changed" && stringValue(event.Payload, "kind") == "jam" {
				jam = boolValue(event.Payload, "active")
				seenJam = seenJam || jam
				sequences = append(sequences, event.Sequence)
			}
			if event.Kind == "emergency_stop_changed" {
				emergency = boolValue(event.Payload, "active")
				seenEmergency = seenEmergency || emergency
				sequences = append(sequences, event.Sequence)
			}
			if event.Kind == "actuator_changed" && stringValue(event.Payload, "signal") == "motor_run_request" && boolValue(event.Payload, "actual") && (jam || emergency) {
				return failed(name, "motor became active while a safety condition was active")
			}
		}
		if !seenJam || !seenEmergency {
			return failed(name, "jam and emergency-stop inputs were not both exercised")
		}
		return passed(name, sequences, "no motor activation bypassed jam or emergency stop")
	case "rejected_write_has_no_effect":
		for _, rejected := range events {
			if rejected.Kind != "write_rejected" {
				continue
			}
			for _, event := range events {
				if event.Kind == "actuator_changed" && event.CorrelationID == rejected.CorrelationID {
					return failed(name, "rejected write changed an actuator")
				}
			}
			return passed(name, []uint64{rejected.Sequence}, "rejected write produced no actuator change")
		}
		return failed(name, "no rejected write was observed")
	case "stuck_sensor_is_attributed":
		var faultSequence, edgeSequence uint64
		for _, event := range events {
			if event.Kind == "fault_changed" && stringValue(event.Payload, "kind") == "stuck_sensor" && boolValue(event.Payload, "active") {
				faultSequence = event.Sequence
			}
			if event.Kind == "sensor_edge" && boolValue(event.Payload, "forced") {
				edgeSequence = event.Sequence
			}
		}
		if faultSequence == 0 || edgeSequence == 0 {
			return failed(name, "stuck-sensor input or attributed edge is missing")
		}
		return passed(name, []uint64{faultSequence, edgeSequence}, "forced sensor edge is attributable to a typed fault")
	case "watchdog_safe_stop":
		for _, expired := range events {
			if expired.Kind != "watchdog_expired" {
				continue
			}
			for _, changed := range events {
				if changed.Sequence >= expired.Sequence && changed.Kind == "actuator_changed" && stringValue(changed.Payload, "signal") == "motor_run_request" && !boolValue(changed.Payload, "actual") {
					return passed(name, []uint64{expired.Sequence, changed.Sequence}, "watchdog expiry forced motor feedback off")
				}
			}
		}
		return failed(name, "watchdog expiry and safe stop were not both observed")
	case "connection_loss_recorded":
		var disconnected, reconnected uint64
		for _, event := range events {
			if event.Kind != "connection_state_changed" {
				continue
			}
			if boolValue(event.Payload, "connected") {
				reconnected = event.Sequence
			} else {
				disconnected = event.Sequence
			}
		}
		if disconnected == 0 || reconnected <= disconnected {
			return failed(name, "disconnect/reconnect lifecycle is incomplete")
		}
		return passed(name, []uint64{disconnected, reconnected}, "disconnect and later reconnect are explicit")
	case "stale_quality_explicit":
		for _, event := range events {
			if event.Kind == "stale_read_returned" {
				return passed(name, []uint64{event.Sequence}, "stale read is explicit in the timeline")
			}
		}
		return failed(name, "no stale read was returned")
	case "restart_preserves_physical_state":
		for _, event := range events {
			if event.Kind == "plant_restarted" && boolValue(event.Payload, "itemsPreserved") {
				return passed(name, []uint64{event.Sequence}, "restart retained the physical item positions")
			}
		}
		return failed(name, "restart did not record preserved physical state")
	default:
		return Verdict{Name: name, Status: "not_evaluated", Detail: "unknown invariant"}
	}
}

func passed(name string, sequences []uint64, detail string) Verdict {
	slices.Sort(sequences)
	return Verdict{Name: name, Status: "pass", EvidenceSequences: slices.Compact(sequences), Detail: detail}
}

func failed(name, detail string) Verdict { return Verdict{Name: name, Status: "fail", Detail: detail} }

func stringValue(payload map[string]any, key string) string {
	value, _ := payload[key].(string)
	return value
}

func boolValue(payload map[string]any, key string) bool {
	value, _ := payload[key].(bool)
	return value
}

func writeJSON(path string, value any) error {
	data, err := json.MarshalIndent(value, "", "  ")
	if err != nil {
		return err
	}
	data = append(data, '\n')
	return os.WriteFile(path, data, evidenceFileMode)
}

func readJSON(path string, destination any) error {
	file, err := os.Open(path)
	if err != nil {
		return err
	}
	defer file.Close()
	decoder := json.NewDecoder(file)
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(destination); err != nil {
		return err
	}
	if err := decoder.Decode(&struct{}{}); err != io.EOF {
		return fmt.Errorf("%s contains trailing JSON", path)
	}
	return nil
}

func decodeStrictJSON(data []byte, destination any) error {
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(destination); err != nil {
		return err
	}
	if err := decoder.Decode(&struct{}{}); err != io.EOF {
		return fmt.Errorf("trailing JSON value")
	}
	return nil
}
