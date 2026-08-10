package spec

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"slices"
	"testing"
)

func TestLoadCheckedInProfileAndScenarios(t *testing.T) {
	root := repositoryRoot(t)
	if _, err := LoadProfile(filepath.Join(root, "contracts", "simulation", "synthetic-conveyor-v1.json")); err != nil {
		t.Fatal(err)
	}
	paths, err := filepath.Glob(filepath.Join(root, "scenarios", "plant", "*.json"))
	if err != nil {
		t.Fatal(err)
	}
	if len(paths) != 3 {
		t.Fatalf("got %d plant scenarios, want 3", len(paths))
	}
	for _, path := range paths {
		if _, err := LoadScenario(path); err != nil {
			t.Errorf("%s: %v", filepath.Base(path), err)
		}
	}
}

func FuzzScenarioDecoderNeverAcceptsUnknownExecutableKinds(f *testing.F) {
	f.Add([]byte(`{"scenarioId":"PLANT-001","schemaVersion":"1","description":"x","seed":1,"profileId":"synthetic-conveyor-v1","clockMode":"virtual","maxSimulationTimeMs":1,"actions":[{"atMs":0,"kind":"run_script"}],"expectedInvariants":["x"]}`))
	f.Fuzz(func(t *testing.T, data []byte) {
		if len(data) > 64*1024 {
			t.Skip()
		}
		var scenario Scenario
		if err := decode(bytes.NewReader(data), &scenario); err == nil {
			if err := scenario.Validate(); err == nil {
				for _, action := range scenario.Actions {
					if action.Kind == "run_script" {
						t.Fatal("decoder accepted executable action")
					}
				}
			}
		}
	})
}

func TestScenarioRejectsExecutableOrUnknownInput(t *testing.T) {
	root := repositoryRoot(t)
	paths, err := filepath.Glob(filepath.Join(root, "scenarios", "invalid", "*.json"))
	if err != nil {
		t.Fatal(err)
	}
	if len(paths) != 3 {
		t.Fatalf("got %d invalid fixtures, want 3", len(paths))
	}
	for _, path := range paths {
		if _, err := LoadScenario(path); err == nil {
			t.Errorf("LoadScenario accepted invalid fixture %s", filepath.Base(path))
		}
	}
}

func TestScenarioRejectsUnknownJSONField(t *testing.T) {
	directory := t.TempDir()
	path := filepath.Join(directory, "scenario.json")
	data := []byte(`{"scenarioId":"PLANT-001","schemaVersion":"1","description":"x","seed":1,"profileId":"synthetic-conveyor-v1","clockMode":"virtual","maxSimulationTimeMs":1,"actions":[],"expectedInvariants":["x"],"surprise":true}`)
	if err := os.WriteFile(path, data, 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := LoadScenario(path); err == nil {
		t.Fatal("LoadScenario accepted an unknown field")
	}
}

func TestProfileRejectsSignalContractDrift(t *testing.T) {
	root := repositoryRoot(t)
	profile, err := LoadProfile(filepath.Join(root, "contracts", "simulation", "synthetic-conveyor-v1.json"))
	if err != nil {
		t.Fatal(err)
	}
	profile.Signals[0].Address = 99
	if err := profile.Validate(); err == nil {
		t.Fatal("profile accepted a known signal at the wrong address")
	}
}

func TestProfileRejectsVersionedTopologyDrift(t *testing.T) {
	root := repositoryRoot(t)
	profile, err := LoadProfile(filepath.Join(root, "contracts", "simulation", "synthetic-conveyor-v1.json"))
	if err != nil {
		t.Fatal(err)
	}
	profile.Topology.Sensors[0].PositionMM++
	if err := profile.Validate(); err == nil {
		t.Fatal("profile accepted topology drift without a new version")
	}
}

func TestScenarioVocabularyIsClosed(t *testing.T) {
	root := repositoryRoot(t)
	scenario, err := LoadScenario(filepath.Join(root, "scenarios", "plant", "PLANT-001-normal-transit.json"))
	if err != nil {
		t.Fatal(err)
	}
	scenario.ScenarioID = "PLANT-ABC"
	if err := scenario.Validate(); err == nil {
		t.Fatal("scenario accepted a non-numeric ID")
	}
	scenario.ScenarioID = "PLANT-001"
	scenario.ExpectedInvariants = append(scenario.ExpectedInvariants, "invented_invariant")
	if err := scenario.Validate(); err == nil {
		t.Fatal("scenario accepted an unknown invariant")
	}
}

func TestActionsAndFaultsRejectIrrelevantPayload(t *testing.T) {
	value := true
	item := &Item{ID: "item", LengthMM: 100, VelocityMMPerSecond: 100, ExpectedExit: "normal"}
	if err := (Action{Kind: "restart_plant", Item: item}).Validate(); err == nil {
		t.Fatal("restart accepted item payload")
	}
	if err := (Action{Kind: "inject_item", Item: item, BoolValue: &value}).Validate(); err == nil {
		t.Fatal("item injection accepted bool payload")
	}
	if err := (Fault{Kind: "jam", Target: "entry", Active: &value}).Validate(); err == nil {
		t.Fatal("jam fault accepted a target")
	}
}

func TestPublishedSchemasMatchRuntimeContracts(t *testing.T) {
	root := repositoryRoot(t)
	profile, err := LoadProfile(filepath.Join(root, "contracts", "simulation", "synthetic-conveyor-v1.json"))
	if err != nil {
		t.Fatal(err)
	}
	profileData, err := os.ReadFile(filepath.Join(root, "contracts", "simulation", "schema", "profile-v1.schema.json"))
	if err != nil {
		t.Fatal(err)
	}
	var profileSchema struct {
		Properties struct {
			UnitID struct {
				Const uint8 `json:"const"`
			} `json:"unitId"`
			WatchdogMS struct {
				Const int64 `json:"const"`
			} `json:"watchdogMs"`
			TickMS struct {
				Const int64 `json:"const"`
			} `json:"tickMs"`
		} `json:"properties"`
		Definitions struct {
			Topology struct {
				Properties struct {
					LineLengthMM struct {
						Const float64 `json:"const"`
					} `json:"lineLengthMm"`
					Zones struct {
						Const []Zone `json:"const"`
					} `json:"zones"`
					Sensors struct {
						Const []Sensor `json:"const"`
					} `json:"sensors"`
				} `json:"properties"`
			} `json:"topology"`
			Signal struct {
				OneOf []struct {
					Const Signal `json:"const"`
				} `json:"oneOf"`
			} `json:"signal"`
		} `json:"$defs"`
	}
	if err := json.Unmarshal(profileData, &profileSchema); err != nil {
		t.Fatal(err)
	}
	schemaSignals := make([]Signal, 0, len(profileSchema.Definitions.Signal.OneOf))
	for _, option := range profileSchema.Definitions.Signal.OneOf {
		schemaSignals = append(schemaSignals, option.Const)
	}
	if profileSchema.Properties.UnitID.Const != profile.UnitID ||
		profileSchema.Properties.WatchdogMS.Const != profile.WatchdogMS ||
		profileSchema.Properties.TickMS.Const != profile.TickMS ||
		profileSchema.Definitions.Topology.Properties.LineLengthMM.Const != profile.Topology.LineLengthMM ||
		!slices.Equal(profileSchema.Definitions.Topology.Properties.Zones.Const, profile.Topology.Zones) ||
		!slices.Equal(profileSchema.Definitions.Topology.Properties.Sensors.Const, profile.Topology.Sensors) ||
		!slices.Equal(schemaSignals, profile.Signals) {
		t.Fatal("published profile schema drifted from the runtime contract")
	}

	scenarioData, err := os.ReadFile(filepath.Join(root, "contracts", "simulation", "schema", "scenario-v1.schema.json"))
	if err != nil {
		t.Fatal(err)
	}
	var scenarioSchema struct {
		Properties struct {
			ExpectedInvariants struct {
				Items struct {
					Enum []string `json:"enum"`
				} `json:"items"`
			} `json:"expectedInvariants"`
		} `json:"properties"`
	}
	if err := json.Unmarshal(scenarioData, &scenarioSchema); err != nil {
		t.Fatal(err)
	}
	if !slices.Equal(scenarioSchema.Properties.ExpectedInvariants.Items.Enum, knownInvariantNames) {
		t.Fatal("published invariant vocabulary drifted from the runtime contract")
	}
}

func repositoryRoot(t *testing.T) string {
	t.Helper()
	root, err := filepath.Abs(filepath.Join("..", "..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	return root
}
