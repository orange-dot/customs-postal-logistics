package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"net"
	"os"
	"time"

	"customs-postal-logistics/simulator/internal/matrixpeer"
)

type probeResult struct {
	Role    string `json:"role"`
	Events  int    `json:"events"`
	Outcome string `json:"outcome"`
}

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "matrix-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	address := flag.String("address", "127.0.0.1:19090", "Matrix simulator TCP address")
	role := flag.String("role", "decisions", "subscription role: decisions or evidence")
	outputPath := flag.String("output", "", "optional JSON result path")
	flag.Parse()
	if *role != "decisions" && *role != "evidence" {
		return fmt.Errorf("unsupported role %q", *role)
	}
	connection, err := net.DialTimeout("tcp", *address, time.Second)
	if err != nil {
		return err
	}
	defer connection.Close()
	_ = connection.SetDeadline(time.Now().Add(2 * time.Second))
	subscription := matrixpeer.Envelope{
		Version: "matrix-synthetic-v1", Kind: "subscribe", Role: *role,
		MessageID:  "subscription-synthetic-probe-" + *role,
		SourceTime: "2026-08-11T09:59:59Z", Body: json.RawMessage(`{"mode":"stream"}`),
	}
	if err := matrixpeer.Write(connection, subscription); err != nil {
		return err
	}
	wantKind := "decision"
	if *role == "evidence" {
		wantKind = "evidence-reference"
	}
	seen := make(map[string]struct{}, 2)
	for range 2 {
		event, err := matrixpeer.Read(connection)
		if err != nil {
			return err
		}
		if event.Role != *role || event.Kind != wantKind {
			return fmt.Errorf("role %s received kind=%s role=%s", *role, event.Kind, event.Role)
		}
		if event.CorrelationID == "" {
			return fmt.Errorf("message %s is uncorrelated", event.MessageID)
		}
		if _, exists := seen[event.MessageID]; exists {
			return fmt.Errorf("duplicate message %s", event.MessageID)
		}
		seen[event.MessageID] = struct{}{}
	}
	result := probeResult{Role: *role, Events: len(seen), Outcome: "pass"}
	encoded, err := json.MarshalIndent(result, "", "  ")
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
