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
	"strconv"
	"time"

	"customs-postal-logistics/simulator/internal/customspeer"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "customs-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	base := flag.String("base", "http://127.0.0.1:18084", "customs peer base address")
	reader := flag.String("reader-credential", "reader-synthetic-proof", "simulation reader credential")
	remote := flag.String("remote-credential", "remote-synthetic-proof", "simulation remote credential")
	manual := flag.String("manual-credential", "manual-synthetic-proof", "simulation manual credential")
	flag.Parse()
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	client := &http.Client{Timeout: 2 * time.Second}
	for _, sequence := range []uint64{1, 3} {
		request := customspeer.StatementRequest{
			RequestID: fmt.Sprintf("customs-probe-%d", sequence),
			Statement: statement(sequence, 1),
		}
		if status, _, err := post(ctx, client, *base+"/v1/customs/statements", "remote-authority-writer", *remote, request); err != nil || status != http.StatusOK {
			return fmt.Errorf("append sequence %d status=%d: %w", sequence, status, err)
		}
	}
	pollResult, err := poll(ctx, client, *base, *reader, 0)
	if err != nil || pollResult.Gap == nil || pollResult.Gap.Expected != 2 {
		return fmt.Errorf("gap was not explicit: %+v %w", pollResult, err)
	}
	request2 := customspeer.StatementRequest{RequestID: "customs-probe-2", Statement: statement(2, 1)}
	if status, _, err := post(ctx, client, *base+"/v1/customs/statements", "remote-authority-writer", *remote, request2); err != nil || status != http.StatusOK {
		return fmt.Errorf("fill gap status=%d: %w", status, err)
	}
	pollResult, err = poll(ctx, client, *base, *reader, 1)
	if err != nil || pollResult.Gap != nil || pollResult.Cursor != 3 {
		return fmt.Errorf("gap recovery failed: %+v %w", pollResult, err)
	}
	resolution := customspeer.ResolutionRequest{
		RequestID: "customs-probe-resolution",
		Resolution: customspeer.Resolution{
			ResolutionID: "probe-resolution", HandlingCaseID: "probe-case",
			RequirementIDs: []string{"probe-requirement"}, EvidenceVersions: []string{"probe-evidence"},
			ActionTime: "2026-08-11T10:00:03Z",
		},
	}
	status, _, err := post(ctx, client, *base+"/v1/customs/resolutions", "manual-operator-writer", *manual, resolution)
	if err != nil || status != http.StatusOK {
		return fmt.Errorf("manual resolution status=%d: %w", status, err)
	}
	later := customspeer.StatementRequest{RequestID: "customs-probe-4", Statement: statement(4, 2)}
	status, _, err = post(ctx, client, *base+"/v1/customs/statements", "remote-authority-writer", *remote, later)
	if err != nil || status != http.StatusOK {
		return fmt.Errorf("later restriction status=%d: %w", status, err)
	}
	fmt.Println("customs-v1 gap correction resolution new-episode PASS")
	return nil
}

func statement(sequence, episode uint64) customspeer.Statement {
	return customspeer.Statement{
		StatementID: fmt.Sprintf("probe-statement-%d", sequence), HandlingCaseID: "probe-case",
		Source: "remote_authority", SourceSequence: sequence, Kind: "control_required",
		RequirementID: "probe-requirement", EvidenceVersion: "probe-evidence",
		Episode: episode, ActionTime: "2026-08-11T10:00:00Z",
	}
}

func poll(ctx context.Context, client *http.Client, base, credential string, cursor uint64) (customspeer.PollResponse, error) {
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, base+"/v1/customs/statements?cursor="+strconv.FormatUint(cursor, 10), nil)
	if err != nil {
		return customspeer.PollResponse{}, err
	}
	request.Header.Set("X-Simulation-Principal", "center-runtime-reader")
	request.Header.Set("X-Simulation-Credential", credential)
	response, err := client.Do(request)
	if err != nil {
		return customspeer.PollResponse{}, err
	}
	defer response.Body.Close()
	var result customspeer.PollResponse
	err = json.NewDecoder(response.Body).Decode(&result)
	return result, err
}

func post(ctx context.Context, client *http.Client, address, principal, credential string, input any) (int, bool, error) {
	payload, err := json.Marshal(input)
	if err != nil {
		return 0, false, err
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, address, bytes.NewReader(payload))
	if err != nil {
		return 0, false, err
	}
	request.Header.Set("X-Simulation-Principal", principal)
	request.Header.Set("X-Simulation-Credential", credential)
	response, err := client.Do(request)
	if err != nil {
		return 0, false, err
	}
	defer response.Body.Close()
	_, _ = io.Copy(io.Discard, response.Body)
	return response.StatusCode, response.Header.Get("X-Idempotent-Replay") == "true", nil
}
