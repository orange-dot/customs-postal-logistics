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

	"customs-postal-logistics/simulator/internal/registrationpeer"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "registration-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	base := flag.String("base", "http://127.0.0.1:18083", "registration peer base address")
	flag.Parse()
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	client := &http.Client{Timeout: 2 * time.Second}
	input := registrationpeer.BatchRequest{
		RequestID: "registration-probe-duplicate", SourceRevision: 11,
		SnapshotTime: "2026-08-11T10:00:00Z",
		Candidates:   []registrationpeer.Candidate{{Scheme: "synthetic", Value: "Probe-1"}},
	}
	first, _, err := post(ctx, client, *base, input, "")
	if err != nil || first != http.StatusOK {
		return fmt.Errorf("normal lookup status=%d: %w", first, err)
	}
	second, replay, err := post(ctx, client, *base, input, "")
	if err != nil || second != http.StatusOK || !replay {
		return fmt.Errorf("duplicate lookup status=%d replay=%t: %w", second, replay, err)
	}
	input.Candidates[0].Value = "conflicting"
	conflict, _, err := post(ctx, client, *base, input, "")
	if err != nil || conflict != http.StatusConflict {
		return fmt.Errorf("conflict lookup status=%d: %w", conflict, err)
	}
	lost := input
	lost.RequestID = "registration-probe-response-loss"
	lost.Candidates[0].Value = "Probe-Loss"
	_, _, _ = post(ctx, client, *base, lost, "once")
	recovered, replay, err := post(ctx, client, *base, lost, "")
	if err != nil || recovered != http.StatusOK || !replay {
		return fmt.Errorf("response-loss recovery status=%d replay=%t: %w", recovered, replay, err)
	}
	fmt.Println("registration-v1 normal duplicate conflict response-loss PASS")
	return nil
}

func post(ctx context.Context, client *http.Client, base string, input registrationpeer.BatchRequest, loss string) (int, bool, error) {
	payload, err := json.Marshal(input)
	if err != nil {
		return 0, false, err
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, base+"/v1/registration/batch-lookup", bytes.NewReader(payload))
	if err != nil {
		return 0, false, err
	}
	if loss != "" {
		request.Header.Set("X-Simulate-Response-Loss", loss)
	}
	response, err := client.Do(request)
	if err != nil {
		return 0, false, err
	}
	defer response.Body.Close()
	_, _ = io.Copy(io.Discard, response.Body)
	return response.StatusCode, response.Header.Get("X-Idempotent-Replay") == "true", nil
}
