package evidence

import (
	"encoding/json"
	"os"
	"path/filepath"
	"slices"
	"testing"

	"customs-postal-logistics/simulator/internal/plant"
	"customs-postal-logistics/simulator/internal/spec"
)

func TestCompleteBundleValidates(t *testing.T) {
	root, err := filepath.Abs(filepath.Join("..", "..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	profile, err := spec.LoadProfile(filepath.Join(root, "contracts", "simulation", "synthetic-conveyor-v1.json"))
	if err != nil {
		t.Fatal(err)
	}
	scenario, err := spec.LoadScenario(filepath.Join(root, "scenarios", "plant", "PLANT-001-normal-transit.json"))
	if err != nil {
		t.Fatal(err)
	}
	directory := t.TempDir()
	writer, err := NewWriter(directory, "test-run", scenario, profile, "deterministic", "go-test")
	if err != nil {
		t.Fatal(err)
	}
	writer.Record(plant.Event{TimeMS: 0, Component: "conveyor-plant", Kind: "item_injected", CorrelationID: "one", Payload: map[string]any{"itemId": "one", "expectedExit": "exception"}})
	for index, sensor := range []string{"entry", "tracking", "exit"} {
		writer.Record(plant.Event{TimeMS: int64(100 + index*100), Component: "conveyor-plant", Kind: "sensor_edge", CorrelationID: "one", Payload: map[string]any{"sensor": sensor, "active": true, "forced": false}})
	}
	writer.Record(plant.Event{TimeMS: 400, Component: "conveyor-plant", Kind: "delayed_actuation_scheduled", CorrelationID: "delay", Payload: map[string]any{"signal": "diverter_exception_request", "delayMs": int64(50)}})
	writer.Record(plant.Event{TimeMS: 450, Component: "conveyor-plant", Kind: "actuator_changed", CorrelationID: "delay", Payload: map[string]any{"signal": "diverter_exception_request", "actual": true}})
	writer.Record(plant.Event{TimeMS: 500, Component: "conveyor-plant", Kind: "item_exited", CorrelationID: "one", Payload: map[string]any{"itemId": "one", "exit": "exception", "expectedExit": "exception"}})
	if err := writer.Finalize(plant.State{NowMS: 500, Items: map[string]float64{}}); err != nil {
		t.Fatal(err)
	}
	if err := Validate(directory); err != nil {
		t.Fatal(err)
	}
}

func TestIncompleteBundleIsRejected(t *testing.T) {
	if err := Validate(t.TempDir()); err == nil {
		t.Fatal("Validate accepted an empty directory")
	}
}

func TestEvidenceSchemaAndValidatorCloseEventKinds(t *testing.T) {
	root, err := filepath.Abs(filepath.Join("..", "..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	data, err := os.ReadFile(filepath.Join(root, "contracts", "simulation", "schema", "evidence-event-v1.schema.json"))
	if err != nil {
		t.Fatal(err)
	}
	var schema struct {
		Properties map[string]struct {
			Enum []string `json:"enum"`
		} `json:"properties"`
	}
	if err := json.Unmarshal(data, &schema); err != nil {
		t.Fatal(err)
	}
	want := slices.Clone(knownEventKinds)
	got := schema.Properties["kind"].Enum
	slices.Sort(want)
	slices.Sort(got)
	if !slices.Equal(got, want) {
		t.Fatalf("schema event kinds = %v, want %v", got, want)
	}
}
