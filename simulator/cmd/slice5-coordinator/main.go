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
	postalCaseID   = "50000000-0000-0000-0000-000000000001"
	routeIntentID  = "50000000-0000-0000-0000-000000000002"
	observationID  = "50000000-0000-0000-0000-000000000003"
	handlingCaseID = "50000000-0000-0000-0000-000000000004"
)

type recognitionEnvelope struct {
	PostalDeviceEpoch uint64 `json:"postalDeviceEpoch"`
	SourceSequence    uint64 `json:"sourceSequence"`
	SourceTime        string `json:"sourceTime"`
}

type sortResult struct {
	Accepted            bool   `json:"accepted"`
	Code                string `json:"code"`
	PhysicalOutcome     string `json:"physicalOutcome"`
	RouteProgress       string `json:"routeProgress"`
	ControllerSlotReady bool   `json:"controllerSlotReady"`
}

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "slice5-coordinator:", err)
		os.Exit(1)
	}
}

func run() error {
	center := flag.String("center", "http://127.0.0.1:18081", "Center Runtime base URL")
	plant := flag.String("plant", "http://127.0.0.1:18080", "integrated v3 plant control URL")
	postal := flag.String("postal", "http://127.0.0.1:19091", "Postal Equipment control URL")
	output := flag.String("output", "", "optional coordinator result path")
	timeout := flag.Duration("timeout", 45*time.Second, "scenario timeout")
	flag.Parse()
	controlToken := os.Getenv("CPL_SIMULATION_CONTROL_TOKEN")
	if controlToken == "" {
		return errors.New("CPL_SIMULATION_CONTROL_TOKEN is required")
	}

	ctx, cancel := context.WithTimeout(context.Background(), *timeout)
	defer cancel()
	client := &http.Client{Timeout: *timeout}
	centerClient := authenticatedClient(controlToken, *timeout)
	if err := waitReady(ctx, centerClient, *center+"/health/live"); err != nil {
		return err
	}
	seed := map[string]any{
		"transitId": "slice5-transit-1", "handlingCaseId": handlingCaseID,
		"postalScheme": "s10", "postalValue": "ITEM-1",
	}
	releasedHandoffURL := *center + "/simulation/v3/released-handoffs"
	if err := expectPostStatus(ctx, client, releasedHandoffURL, seed, http.StatusUnauthorized); err != nil {
		return fmt.Errorf("unauthenticated simulation request was not rejected: %w", err)
	}
	malformed := map[string]any{
		"transitId": " ", "handlingCaseId": handlingCaseID,
		"postalScheme": "s10", "postalValue": "ITEM-1",
	}
	if err := expectPostStatus(ctx, centerClient, releasedHandoffURL, malformed, http.StatusBadRequest); err != nil {
		return fmt.Errorf("malformed released handoff was not rejected: %w", err)
	}
	if err := retryAccepted(ctx, centerClient, releasedHandoffURL, seed); err != nil {
		return err
	}
	if _, err := post(ctx, client, *plant+"/v3/actions", map[string]any{
		"kind": "set_postal_occupancy", "occupancyCount": 1,
	}); err != nil {
		return err
	}
	recognitionPayload := map[string]any{
		"kind": "inject_recognition",
		"recognition": map[string]any{
			"observationId": observationID, "recognitionOutcome": "Recognized",
			"postalIdentifier": "s10:ITEM-1", "routingCode": "RS-BG",
		},
	}
	body, err := post(ctx, client, *postal+"/v1/actions", recognitionPayload)
	if err != nil {
		return err
	}
	var recognition recognitionEnvelope
	if err := json.Unmarshal(body, &recognition); err != nil {
		return err
	}
	request := map[string]any{
		"postalSortCaseId": postalCaseID, "routeIntentId": routeIntentID,
		"readObservationId": observationID, "transitId": "slice5-transit-1",
		"handlingCaseId": handlingCaseID, "postalScheme": "s10", "postalValue": "ITEM-1",
		"recognitionOutcome": "Recognized", "observedPostalScheme": "s10",
		"observedPostalValue": "ITEM-1", "routingCode": "RS-BG",
		"postalDeviceEpoch": recognition.PostalDeviceEpoch,
		"sourceSequence":    recognition.SourceSequence, "sourceTime": recognition.SourceTime,
	}
	body, err = post(ctx, centerClient, *center+"/simulation/v3/postal/sorts", request)
	if err != nil {
		return err
	}
	var result sortResult
	if err := json.Unmarshal(body, &result); err != nil {
		return err
	}
	if !result.Accepted || result.PhysicalOutcome != "PlannedRouteConfirmed" ||
		result.RouteProgress != "ControllerCleared" || !result.ControllerSlotReady {
		return fmt.Errorf("unexpected postal result: %s", body)
	}
	if *output != "" {
		if err := os.WriteFile(*output, append(body, '\n'), 0o644); err != nil {
			return err
		}
	}
	fmt.Println("Slice 5 Compose scenario physically confirmed and controller-cleared PASS")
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

func waitReady(ctx context.Context, client *http.Client, url string) error {
	ticker := time.NewTicker(100 * time.Millisecond)
	defer ticker.Stop()
	for {
		request, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
		if err != nil {
			return err
		}
		response, err := client.Do(request)
		if err == nil {
			_ = response.Body.Close()
			if response.StatusCode == http.StatusOK {
				return nil
			}
		}
		select {
		case <-ctx.Done():
			return fmt.Errorf("center readiness: %w", context.Cause(ctx))
		case <-ticker.C:
		}
	}
}

func retryAccepted(ctx context.Context, client *http.Client, url string, value any) error {
	ticker := time.NewTicker(100 * time.Millisecond)
	defer ticker.Stop()
	for {
		_, err := post(ctx, client, url, value)
		if err == nil {
			return nil
		}
		select {
		case <-ctx.Done():
			return fmt.Errorf("released handoff seed: %w", errors.Join(err, context.Cause(ctx)))
		case <-ticker.C:
		}
	}
}

func post(ctx context.Context, client *http.Client, url string, value any) ([]byte, error) {
	status, body, err := sendPost(ctx, client, url, value)
	if err != nil {
		return nil, err
	}
	if status < 200 || status >= 300 {
		return nil, fmt.Errorf("POST %s returned %d: %s", url, status, body)
	}
	return body, nil
}

func expectPostStatus(
	ctx context.Context,
	client *http.Client,
	url string,
	value any,
	expected int,
) error {
	status, body, err := sendPost(ctx, client, url, value)
	if err != nil {
		return err
	}
	if status != expected {
		return fmt.Errorf("POST %s returned %d, want %d: %s", url, status, expected, body)
	}
	return nil
}

func sendPost(ctx context.Context, client *http.Client, url string, value any) (int, []byte, error) {
	payload, err := json.Marshal(value)
	if err != nil {
		return 0, nil, err
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, url, bytes.NewReader(payload))
	if err != nil {
		return 0, nil, err
	}
	request.Header.Set("Content-Type", "application/json")
	response, err := client.Do(request)
	if err != nil {
		return 0, nil, err
	}
	defer response.Body.Close()
	body, err := io.ReadAll(io.LimitReader(response.Body, 64*1024))
	if err != nil {
		return 0, nil, err
	}
	return response.StatusCode, body, nil
}
