package main

import (
	"bytes"
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"net/http"
	"os"
	"time"

	"customs-postal-logistics/simulator/internal/spec"
	"github.com/grid-x/modbus"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "plant-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	profilePath := flag.String("profile", "", "path to the synthetic profile")
	scenarioPath := flag.String("scenario", "", "path to the data-only scenario")
	modbusAddress := flag.String("modbus-address", "127.0.0.1:1502", "plant Modbus TCP address")
	controlURL := flag.String("control-url", "http://127.0.0.1:18080", "plant control base URL")
	logPath := flag.String("log-file", "", "optional durable probe log path")
	flag.Parse()
	if *profilePath == "" || *scenarioPath == "" {
		return fmt.Errorf("profile and scenario are required")
	}
	profile, err := spec.LoadProfile(*profilePath)
	if err != nil {
		return err
	}
	scenario, err := spec.LoadScenario(*scenarioPath)
	if err != nil {
		return err
	}
	if profile.ProfileID != scenario.ProfileID {
		return fmt.Errorf("profile mismatch")
	}
	output := io.Writer(os.Stdout)
	if *logPath != "" {
		file, err := os.OpenFile(*logPath, os.O_CREATE|os.O_WRONLY|os.O_TRUNC, 0o644)
		if err != nil {
			return err
		}
		defer file.Close()
		output = io.MultiWriter(os.Stdout, file)
	}

	timeout := 15 * time.Second
	if scenario.ClockMode == "wall" {
		timeout += time.Duration(scenario.MaxSimulationTimeMS) * time.Millisecond
	}
	ctx, cancel := context.WithTimeout(context.Background(), timeout)
	defer cancel()
	if err := waitReady(ctx, *controlURL); err != nil {
		return err
	}
	client := &probeClient{address: *modbusAddress, unitID: profile.UnitID}
	if err := client.connect(ctx); err != nil {
		return fmt.Errorf("connect Modbus probe: %w", err)
	}
	defer client.close()

	started := time.Now()
	var currentMS int64
	for index, action := range scenario.Actions {
		if scenario.ClockMode == "virtual" {
			if err := postControl(ctx, *controlURL, fmt.Sprintf("probe-%03d-advance", index), map[string]any{
				"kind": "advance_time", "durationMs": action.AtMS - currentMS,
			}); err != nil {
				return err
			}
		} else if err := waitUntil(ctx, started.Add(time.Duration(action.AtMS)*time.Millisecond)); err != nil {
			return err
		}
		currentMS = action.AtMS
		fmt.Fprintf(output, "action=%03d atMs=%d kind=%s\n", index, action.AtMS, action.Kind)
		if err := execute(ctx, client, *controlURL, profile, action, index); err != nil {
			return fmt.Errorf("action %d (%s): %w", index, action.Kind, err)
		}
	}
	if scenario.ClockMode == "virtual" {
		if err := postControl(ctx, *controlURL, "probe-final-advance", map[string]any{
			"kind": "advance_time", "durationMs": scenario.MaxSimulationTimeMS - currentMS,
		}); err != nil {
			return err
		}
	} else if err := waitUntil(ctx, started.Add(time.Duration(scenario.MaxSimulationTimeMS)*time.Millisecond)); err != nil {
		return err
	}
	fmt.Fprintf(output, "scenario=%s result=probe-complete clock=%s\n", scenario.ScenarioID, scenario.ClockMode)
	return nil
}

func execute(ctx context.Context, client *probeClient, controlURL string, profile spec.Profile, action spec.Action, index int) error {
	correlationID := fmt.Sprintf("probe-%03d", index)
	var err error
	switch action.Kind {
	case "inject_item":
		err = postControl(ctx, controlURL, correlationID, map[string]any{"kind": action.Kind, "item": action.Item})
	case "inject_fault":
		err = postControl(ctx, controlURL, correlationID, map[string]any{"kind": action.Kind, "fault": action.Fault})
	case "set_emergency_stop", "set_connection_state":
		err = postControl(ctx, controlURL, correlationID, map[string]any{"kind": action.Kind, "boolValue": action.BoolValue})
		if err == nil && action.Kind == "set_connection_state" {
			if !*action.BoolValue {
				err = client.close()
			} else {
				err = client.connectWithRetry(ctx)
			}
		}
	case "restart_plant":
		err = postControl(ctx, controlURL, correlationID, map[string]any{"kind": action.Kind})
	case "write_coil":
		signal, ok := profile.Signal(action.Target)
		if !ok {
			return fmt.Errorf("missing signal %s", action.Target)
		}
		value := uint16(0)
		if *action.BoolValue {
			value = 0xff00
		}
		_, err = client.client.WriteSingleCoil(ctx, signal.Address, value)
	case "write_register":
		signal, ok := profile.Signal(action.Target)
		if !ok {
			return fmt.Errorf("missing signal %s", action.Target)
		}
		_, err = client.client.WriteSingleRegister(ctx, signal.Address, *action.UintValue)
	case "read_discrete_inputs":
		_, err = client.client.ReadDiscreteInputs(ctx, 0, 7)
	case "read_input_registers":
		_, err = client.client.ReadInputRegisters(ctx, 0, 3)
	default:
		return fmt.Errorf("unsupported action %q", action.Kind)
	}
	if action.ExpectError {
		if err == nil {
			return fmt.Errorf("expected a bounded protocol error")
		}
		return nil
	}
	return err
}

type probeClient struct {
	address string
	unitID  uint8
	handler *modbus.TCPClientHandler
	client  modbus.Client
}

func (client *probeClient) connect(ctx context.Context) error {
	if client.handler != nil {
		_ = client.handler.Close()
	}
	handler := modbus.NewTCPClientHandler(client.address)
	handler.Timeout = 2 * time.Second
	handler.IdleTimeout = -1
	handler.SetSlave(client.unitID)
	if err := handler.Connect(ctx); err != nil {
		return err
	}
	client.handler = handler
	client.client = modbus.NewClient(handler)
	return nil
}

func (client *probeClient) connectWithRetry(ctx context.Context) error {
	ticker := time.NewTicker(50 * time.Millisecond)
	defer ticker.Stop()
	for {
		if err := client.connect(ctx); err == nil {
			return nil
		}
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-ticker.C:
		}
	}
}

func (client *probeClient) close() error {
	if client.handler == nil {
		return nil
	}
	err := client.handler.Close()
	client.handler = nil
	client.client = nil
	return err
}

func waitReady(ctx context.Context, controlURL string) error {
	ticker := time.NewTicker(50 * time.Millisecond)
	defer ticker.Stop()
	for {
		request, err := http.NewRequestWithContext(ctx, http.MethodGet, controlURL+"/health/ready", nil)
		if err != nil {
			return err
		}
		response, err := http.DefaultClient.Do(request)
		if err == nil {
			_ = response.Body.Close()
			if response.StatusCode == http.StatusOK {
				return nil
			}
		}
		select {
		case <-ctx.Done():
			return fmt.Errorf("plant readiness: %w", ctx.Err())
		case <-ticker.C:
		}
	}
}

func postControl(ctx context.Context, controlURL, correlationID string, value any) error {
	data, err := json.Marshal(value)
	if err != nil {
		return err
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, controlURL+"/v1/actions", bytes.NewReader(data))
	if err != nil {
		return err
	}
	request.Header.Set("Content-Type", "application/json")
	request.Header.Set("X-Correlation-ID", correlationID)
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		body, _ := io.ReadAll(io.LimitReader(response.Body, 4*1024))
		return fmt.Errorf("control status %d: %s", response.StatusCode, body)
	}
	return nil
}

func waitUntil(ctx context.Context, target time.Time) error {
	duration := time.Until(target)
	if duration <= 0 {
		return nil
	}
	timer := time.NewTimer(duration)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		return ctx.Err()
	case <-timer.C:
		return nil
	}
}
