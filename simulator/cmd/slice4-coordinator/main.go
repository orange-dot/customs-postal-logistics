package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net/http"
	"os"
	"time"
)

const (
	transitID      = "transit-sim-016"
	handlingCaseID = "50000000-0000-0000-0000-000000000001"
)

type config struct {
	center       string
	plant        string
	customs      string
	controlToken string
	environment  string
	timeout      time.Duration
}

type centerState struct {
	AggregateRevision int64          `json:"aggregateRevision"`
	LineMode          string         `json:"lineMode"`
	Transits          []transitState `json:"transits"`
}

type transitState struct {
	TransitID          string `json:"transitId"`
	HandlingCaseID     string `json:"handlingCaseId"`
	XrayOwnership      string `json:"xrayOwnership"`
	Location           string `json:"location"`
	CustomsDisposition string `json:"customsDisposition"`
	PhysicalOutcome    string `json:"physicalOutcome"`
}

type plantSnapshot struct {
	Epoch                uint64   `json:"epoch"`
	Sequence             uint64   `json:"sequence"`
	SourceRevision       uint64   `json:"sourceRevision"`
	FreshnessMS          uint16   `json:"freshnessMs"`
	CandidateHashes      []uint64 `json:"candidateHashes"`
	CandidateOverflow    bool     `json:"candidateOverflow"`
	UpstreamBoundary     bool     `json:"upstreamBoundary"`
	DownstreamBoundary   bool     `json:"downstreamBoundary"`
	DP2OccupancyCount    uint16   `json:"dp2OccupancyCount"`
	DP2OccupancyCoherent bool     `json:"dp2OccupancyCoherent"`
	Confirmation         uint16   `json:"confirmation"`
}

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "slice4-coordinator:", err)
		os.Exit(1)
	}
}

func run() error {
	cfg := config{}
	flag.StringVar(&cfg.center, "center", "http://127.0.0.1:18081", "Center Runtime base address")
	flag.StringVar(&cfg.plant, "plant", "http://127.0.0.1:18080", "integrated plant control base address")
	flag.StringVar(&cfg.customs, "customs", "http://127.0.0.1:18084", "customs peer base address")
	flag.StringVar(&cfg.environment, "environment", "simulation", "execution environment")
	flag.DurationVar(&cfg.timeout, "timeout", 30*time.Second, "scenario deadline")
	flag.Parse()
	if cfg.environment != "simulation" {
		return errors.New("Slice 4 coordinator is non-production only")
	}
	cfg.controlToken = os.Getenv("CPL_SIMULATION_CONTROL_TOKEN")
	if cfg.controlToken == "" {
		return errors.New("CPL_SIMULATION_CONTROL_TOKEN is required")
	}

	ctx, cancel := context.WithTimeout(context.Background(), cfg.timeout)
	defer cancel()
	client := &http.Client{Timeout: 2 * time.Second}
	centerClient := authenticatedClient(cfg.controlToken, 2*time.Second)
	if err := waitOperational(ctx, centerClient, cfg.center); err != nil {
		return err
	}
	if err := post(centerClient, cfg.center+"/simulation/v2/transits", map[string]any{
		"transitId": transitID, "handlingCaseId": nil,
		"postalScheme": "synthetic-hash64", "postalValue": "0000000000000016",
		"location": "dp1", "route": "import",
	}, http.StatusAccepted); err != nil {
		return err
	}

	initial := plantSnapshot{
		Epoch: 1, Sequence: 4, SourceRevision: 1, FreshnessMS: 10,
		CandidateHashes: []uint64{0x16}, DP2OccupancyCoherent: true,
	}
	if err := setSnapshot(client, cfg.plant, initial); err != nil {
		return err
	}
	if _, err := waitTransit(ctx, centerClient, cfg.center, func(transit transitState) bool {
		return transit.HandlingCaseID == handlingCaseID &&
			transit.XrayOwnership == "HandoffToXrayPending"
	}); err != nil {
		return fmt.Errorf("registration or X-ray handoff did not complete: %w", err)
	}

	initial.Sequence = 6
	initial.UpstreamBoundary = true
	if err := setSnapshot(client, cfg.plant, initial); err != nil {
		return err
	}
	if _, err := waitTransit(ctx, centerClient, cfg.center, func(transit transitState) bool {
		return transit.XrayOwnership == "XrayOperationActive" ||
			transit.XrayOwnership == "HandbackPending"
	}); err != nil {
		return fmt.Errorf("independent upstream observation was not applied: %w", err)
	}
	initial.Sequence = 8
	initial.UpstreamBoundary = false
	if err := setSnapshot(client, cfg.plant, initial); err != nil {
		return err
	}
	if err := postCustomsRelease(client, cfg.customs); err != nil {
		return err
	}
	if _, err := waitTransit(ctx, centerClient, cfg.center, func(transit transitState) bool {
		return transit.XrayOwnership == "HandbackPending" &&
			transit.CustomsDisposition == "ReleaseReady"
	}); err != nil {
		return fmt.Errorf("X-ray return or customs release did not become durable: %w", err)
	}

	initial.Sequence = 10
	initial.DownstreamBoundary = true
	if err := setSnapshot(client, cfg.plant, initial); err != nil {
		return err
	}
	if _, err := waitTransit(ctx, centerClient, cfg.center, func(transit transitState) bool {
		return transit.XrayOwnership == "MainLineReturned"
	}); err != nil {
		return fmt.Errorf("independent downstream observation was not applied: %w", err)
	}

	initial.Sequence = 12
	initial.DownstreamBoundary = false
	initial.DP2OccupancyCount = 1
	if err := setSnapshot(client, cfg.plant, initial); err != nil {
		return err
	}
	state, err := waitTransit(ctx, centerClient, cfg.center, func(transit transitState) bool {
		return transit.PhysicalOutcome == "ReleasedHandoffConfirmed"
	})
	if err != nil {
		return fmt.Errorf("release was not physically confirmed: %w", err)
	}

	if err := post(centerClient, cfg.center+"/simulation/v2/transits", map[string]any{
		"transitId": transitID, "handlingCaseId": nil,
		"postalScheme": "synthetic-hash64", "postalValue": "0000000000000016",
		"location": "dp1", "route": "import",
	}, http.StatusAccepted); err != nil {
		return fmt.Errorf("duplicate input proof failed: %w", err)
	}
	count := 0
	for _, transit := range state.Transits {
		if transit.TransitID == transitID && transit.PhysicalOutcome == "ReleasedHandoffConfirmed" {
			count++
		}
	}
	if count != 1 {
		return fmt.Errorf("durable projection contains %d confirmed target transits", count)
	}
	fmt.Println("Slice 4 Compose scenario reached one physically confirmed release through the real host.")
	return nil
}

type bearerTransport struct {
	token string
	base  http.RoundTripper
}

func (transport bearerTransport) RoundTrip(request *http.Request) (*http.Response, error) {
	clone := request.Clone(request.Context())
	clone.Header.Set("Authorization", "Bearer "+transport.token)
	return transport.base.RoundTrip(clone)
}

func authenticatedClient(token string, timeout time.Duration) *http.Client {
	return &http.Client{
		Timeout:   timeout,
		Transport: bearerTransport{token: token, base: http.DefaultTransport},
		CheckRedirect: func(*http.Request, []*http.Request) error {
			return http.ErrUseLastResponse
		},
	}
}

func postCustomsRelease(client *http.Client, base string) error {
	return post(client, base+"/v1/customs/statements", map[string]any{
		"requestId": "sim-016-compose-customs-release",
		"statement": map[string]any{
			"statementId": "sim-016-compose-release", "handlingCaseId": handlingCaseID,
			"source": "remote_authority", "sourceSequence": 1,
			"kind": "release_authorised", "requirementId": "release",
			"evidenceVersion": "synthetic-v1", "episode": 1,
			"actionTime": "2026-08-12T00:00:01Z",
		},
	}, http.StatusOK, func(request *http.Request) {
		request.Header.Set("X-Simulation-Principal", "remote-authority-writer")
		request.Header.Set("X-Simulation-Credential", "remote-synthetic-proof")
	})
}

func setSnapshot(client *http.Client, base string, snapshot plantSnapshot) error {
	return post(client, base+"/v2/actions", map[string]any{
		"kind": "set_snapshot", "snapshot": snapshot,
	}, http.StatusOK)
}

// waitOperational waits until the line has applied a coherent plant snapshot.
// Center Runtime exposes state in Starting mode before it processes requests,
// so a transit posted then waits for the whole cold start.
func waitOperational(ctx context.Context, client *http.Client, base string) error {
	if _, err := waitState(ctx, client, base, func(state centerState) bool {
		return state.LineMode == "Operational"
	}); err != nil {
		return fmt.Errorf("line did not become operational: %w", err)
	}
	return nil
}

func waitTransit(
	ctx context.Context,
	client *http.Client,
	base string,
	ready func(transitState) bool,
) (centerState, error) {
	return waitState(ctx, client, base, func(state centerState) bool {
		for _, transit := range state.Transits {
			if transit.TransitID == transitID && ready(transit) {
				return true
			}
		}
		return false
	})
}

func waitState(
	ctx context.Context,
	client *http.Client,
	base string,
	ready func(centerState) bool,
) (centerState, error) {
	ticker := time.NewTicker(50 * time.Millisecond)
	defer ticker.Stop()
	var last centerState
	for {
		request, err := http.NewRequestWithContext(ctx, http.MethodGet, base+"/simulation/v2/state", nil)
		if err != nil {
			return centerState{}, err
		}
		response, err := client.Do(request)
		if err == nil {
			var state centerState
			decodeErr := json.NewDecoder(response.Body).Decode(&state)
			_ = response.Body.Close()
			if response.StatusCode == http.StatusOK && decodeErr == nil && ready(state) {
				return state, nil
			}
			if response.StatusCode == http.StatusOK && decodeErr == nil {
				last = state
			}
		}
		select {
		case <-ctx.Done():
			return centerState{}, fmt.Errorf("%w; last state=%+v", ctx.Err(), last)
		case <-ticker.C:
		}
	}
}

func post(
	client *http.Client,
	address string,
	input any,
	expected int,
	decorate ...func(*http.Request),
) error {
	payload, err := json.Marshal(input)
	if err != nil {
		return err
	}
	request, err := http.NewRequest(http.MethodPost, address, bytes.NewReader(payload))
	if err != nil {
		return err
	}
	request.Header.Set("Content-Type", "application/json")
	for _, apply := range decorate {
		apply(request)
	}
	response, err := client.Do(request)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	body, err := io.ReadAll(io.LimitReader(response.Body, 64*1024))
	if err != nil {
		return err
	}
	if response.StatusCode != expected {
		return fmt.Errorf("POST %s status=%d body=%s", address, response.StatusCode, body)
	}
	return nil
}
