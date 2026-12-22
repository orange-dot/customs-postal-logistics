// Command independent-control-probe is the independent reference driver for the
// synthetic independent-control peer. It executes one data-only scenario case
// and records what it observed; the gate judges the result afterwards.
package main

import (
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"os"
	"time"
)

const stepTimeout = 10 * time.Second

type contract struct {
	ContractVersion string `json:"contractVersion"`
	SourceAuthority string `json:"sourceAuthority"`
	Frame           struct {
		MaximumBodyBytes uint32 `json:"maximumBodyBytes"`
	} `json:"frame"`
	Authentication struct {
		Principal string `json:"principal"`
	} `json:"authentication"`
	Channels map[string]struct {
		PeerKinds []string `json:"peerKinds"`
	} `json:"channels"`
	Heartbeat struct {
		IntervalMs int64 `json:"intervalMs"`
		TimeoutMs  int64 `json:"timeoutMs"`
	} `json:"heartbeat"`
}

func (contract contract) interval() time.Duration {
	return time.Duration(contract.Heartbeat.IntervalMs) * time.Millisecond
}

func (contract contract) timeout() time.Duration {
	return time.Duration(contract.Heartbeat.TimeoutMs) * time.Millisecond
}

type scenario struct {
	Cases []scenarioCase `json:"cases"`
}

type scenarioCase struct {
	CaseID string `json:"caseId"`
	Steps  []step `json:"steps"`
}

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "independent-control-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	profilePath := flag.String("profile", "", "public independent-control profile")
	scenarioPath := flag.String("scenario", "", "scenario file")
	caseID := flag.String("case", "", "scenario case to execute")
	control := flag.String("control-channel", "", "control channel address")
	data := flag.String("data-channel", "", "data channel address")
	simulation := flag.String("simulation", "", "simulation control address")
	output := flag.String("output", "", "result path")
	flag.Parse()

	var reviewed contract
	if err := load(*profilePath, &reviewed); err != nil {
		return err
	}
	var catalog scenario
	if err := load(*scenarioPath, &catalog); err != nil {
		return err
	}
	key := os.Getenv("CPL_INDEPENDENT_CONTROL_TOKEN")
	if key == "" {
		return errors.New("CPL_INDEPENDENT_CONTROL_TOKEN is required")
	}
	for _, candidate := range catalog.Cases {
		if candidate.CaseID != *caseID {
			continue
		}
		runner := newRunner(reviewed, map[string]string{"control": *control, "data": *data}, *simulation, []byte(key))
		result, runErr := runner.execute(candidate)
		content, err := json.MarshalIndent(result, "", "  ")
		if err != nil {
			return errors.Join(runErr, err)
		}
		return errors.Join(runErr, os.WriteFile(*output, append(content, '\n'), 0o644))
	}
	return fmt.Errorf("scenario has no case %q", *caseID)
}

func load(path string, destination any) error {
	content, err := os.ReadFile(path)
	if err != nil {
		return err
	}
	return json.Unmarshal(content, destination)
}
