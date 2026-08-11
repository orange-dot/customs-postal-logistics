package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"os/exec"
	"strings"
	"time"

	"customs-postal-logistics/simulator/internal/xrayserial"
)

type checkResult struct {
	Profile string `json:"profile"`
	Fault   string `json:"fault"`
	Status  string `json:"status"`
}

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "xray-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	emulator := flag.String("emulator", "", "path to the xrayd executable")
	outputPath := flag.String("output", "", "optional JSON result path")
	flag.Parse()
	if *emulator == "" {
		return errors.New("emulator is required")
	}

	checks := []struct {
		mode  xrayserial.Mode
		fault xrayserial.Fault
	}{
		{mode: xrayserial.RS232, fault: xrayserial.NoFault},
		{mode: xrayserial.RS485, fault: xrayserial.NoFault},
		{mode: xrayserial.RS232, fault: xrayserial.CorruptFrame},
		{mode: xrayserial.RS232, fault: xrayserial.Silence},
		{mode: xrayserial.RS232, fault: xrayserial.WrongIdentity},
		{mode: xrayserial.RS232, fault: xrayserial.LateClear},
		{mode: xrayserial.RS232, fault: xrayserial.DuplicateTransition},
		{mode: xrayserial.RS232, fault: xrayserial.Disconnect},
		{mode: xrayserial.RS232, fault: xrayserial.Busy},
		{mode: xrayserial.RS232, fault: xrayserial.EquipmentFault},
	}
	results := make([]checkResult, 0, len(checks))
	for _, check := range checks {
		if err := probe(*emulator, check.mode, check.fault); err != nil {
			return fmt.Errorf("profile=%s fault=%s: %w", check.mode, check.fault, err)
		}
		results = append(results, checkResult{Profile: string(check.mode), Fault: string(check.fault), Status: "pass"})
	}
	encoded, err := json.MarshalIndent(results, "", "  ")
	if err != nil {
		return err
	}
	encoded = append(encoded, '\n')
	if *outputPath != "" {
		if err := os.WriteFile(*outputPath, encoded, 0o644); err != nil {
			return err
		}
	}
	_, err = os.Stdout.Write(encoded)
	return err
}

func probe(executable string, mode xrayserial.Mode, fault xrayserial.Fault) error {
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	arguments := []string{
		"-mode", string(mode), "-fault", string(fault), "-delay", "35ms", "-chunk-bytes", "1",
	}
	command := exec.CommandContext(ctx, executable, arguments...)
	input, err := command.StdinPipe()
	if err != nil {
		return err
	}
	output, err := command.StdoutPipe()
	if err != nil {
		return err
	}
	var stderr strings.Builder
	command.Stderr = &stderr
	if err := command.Start(); err != nil {
		return err
	}
	defer func() {
		_ = input.Close()
		cancel()
		_ = command.Wait()
	}()

	profile := xrayserial.Profile{Mode: mode, MaxPayload: 1024}
	if mode == xrayserial.RS485 {
		profile.Address = 17
	}
	ready, err := readWithin(output, profile, time.Second)
	if err != nil || ready.Kind != xrayserial.Ready {
		return fmt.Errorf("read ready: kind=%x err=%w stderr=%s", ready.Kind, err, stderr.String())
	}
	correlation := "corr-synthetic-probe"
	if err := xrayserial.WriteFrame(input, profile, xrayserial.Message{
		Kind: xrayserial.AcquireRequest, CorrelationID: correlation, StudyReference: "study-synthetic-probe",
	}); err != nil {
		return err
	}

	switch fault {
	case xrayserial.CorruptFrame:
		if _, err := readWithin(output, profile, time.Second); err == nil {
			return errors.New("corrupt frame decoded successfully")
		}
		return nil
	case xrayserial.Silence:
		if _, err := readWithin(output, profile, 100*time.Millisecond); err == nil {
			return errors.New("silent emulator replied")
		}
		return nil
	case xrayserial.Disconnect:
		if _, err := readWithin(output, profile, time.Second); err == nil {
			return errors.New("disconnected emulator replied")
		}
		return nil
	case xrayserial.Busy:
		return requireKind(output, profile, xrayserial.DeviceBusy)
	case xrayserial.EquipmentFault:
		return requireKind(output, profile, xrayserial.DeviceFault)
	case xrayserial.NoFault, xrayserial.WrongIdentity, xrayserial.LateClear, xrayserial.DuplicateTransition:
	default:
		return fmt.Errorf("probe does not recognize fault %q", fault)
	}

	accepted, err := readWithin(output, profile, time.Second)
	if err != nil {
		return err
	}
	if accepted.Kind != xrayserial.AcquisitionAccepted {
		return fmt.Errorf("got %x, want acquisition accepted", accepted.Kind)
	}
	if fault == xrayserial.WrongIdentity {
		if accepted.CorrelationID == correlation {
			return errors.New("wrong-identity fault retained correlation")
		}
		return nil
	}
	if accepted.CorrelationID != correlation {
		return errors.New("acquisition response changed correlation")
	}
	if err := requireKind(output, profile, xrayserial.ItemDisplayed); err != nil {
		return err
	}
	if err := requireKind(output, profile, xrayserial.EvidenceReady); err != nil {
		return err
	}
	if fault == xrayserial.DuplicateTransition {
		return requireKind(output, profile, xrayserial.EvidenceReady)
	}

	if err := xrayserial.WriteFrame(input, profile, xrayserial.Message{Kind: xrayserial.ClearRequest, CorrelationID: correlation}); err != nil {
		return err
	}
	started := time.Now()
	if err := requireKind(output, profile, xrayserial.ItemCleared); err != nil {
		return err
	}
	if fault == xrayserial.LateClear && time.Since(started) < 25*time.Millisecond {
		return errors.New("late clear arrived before configured delay")
	}
	return nil
}

func requireKind(reader io.Reader, profile xrayserial.Profile, want xrayserial.Kind) error {
	message, err := readWithin(reader, profile, time.Second)
	if err != nil {
		return err
	}
	if message.Kind != want {
		return fmt.Errorf("got kind %x, want %x", message.Kind, want)
	}
	return nil
}

func readWithin(reader io.Reader, profile xrayserial.Profile, timeout time.Duration) (xrayserial.Message, error) {
	type result struct {
		message xrayserial.Message
		err     error
	}
	results := make(chan result, 1)
	go func() {
		message, err := xrayserial.ReadFrame(reader, profile)
		results <- result{message: message, err: err}
	}()
	timer := time.NewTimer(timeout)
	defer timer.Stop()
	select {
	case got := <-results:
		return got.message, got.err
	case <-timer.C:
		return xrayserial.Message{}, errors.New("serial response timed out")
	}
}
