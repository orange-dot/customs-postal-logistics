package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"net"
	"net/http"
	"os"
	"time"

	"customs-postal-logistics/simulator/internal/postaldevice"
	"customs-postal-logistics/simulator/internal/postalprotocol"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "postal-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	address := flag.String("address", "127.0.0.1:19090", "Postal Equipment TCP address")
	control := flag.String("control", "http://127.0.0.1:19091", "postal control base address")
	output := flag.String("output", "", "optional JSON result path")
	flag.Parse()
	results := make([]map[string]any, 0, 16)

	connection, err := dial(*address)
	if err != nil {
		return err
	}
	defer connection.Close()
	prepare := routeRequest("PreparePostalRoute", "request-prepare", "operation-prepare", 7, 0, 7, false)
	responses, err := exchange(connection, prepare, 2)
	if err != nil {
		return err
	}
	if err := expectStatus(responses[0], "Accepted"); err != nil {
		return err
	}
	results = append(results, result("normal-prepare", "pass"))

	responses, err = exchange(connection, prepare, 1)
	if err != nil || expectStatus(responses[0], "Accepted") != nil {
		return fmt.Errorf("duplicate prepare: %w", err)
	}
	results = append(results, result("duplicate", "pass"))

	conflict := prepare
	conflict.OwnerEpoch = 8
	responses, err = exchange(connection, conflict, 1)
	if err != nil || expectStatus(responses[0], "Conflict") != nil {
		return fmt.Errorf("operation conflict: %w", err)
	}
	results = append(results, result("conflict", "pass"))

	second := routeRequest("PreparePostalRoute", "request-capacity", "operation-capacity", 7, 1, 8, false)
	responses, err = exchange(connection, second, 2)
	if err != nil || expectStatus(responses[0], "Rejected") != nil {
		return fmt.Errorf("capacity one: %w", err)
	}
	results = append(results, result("capacity-one", "pass"))

	clear := routeRequest("ClearPostalRoute", "request-clear", "operation-clear", 7, 1, 7, false)
	responses, err = exchange(connection, clear, 2)
	if err != nil || expectStatus(responses[0], "Cleared") != nil {
		return fmt.Errorf("normal clear: %w", err)
	}
	results = append(results, result("normal-clear", "pass"))

	if err := post(*control, map[string]any{"kind": "set_faults", "faults": postaldevice.Faults{ResponseLoss: true}}); err != nil {
		return err
	}
	lost := routeRequest("PreparePostalRoute", "request-loss", "operation-loss", 8, 1, 7, false)
	if _, err := exchange(connection, lost, 2); err == nil {
		return errors.New("response loss was reported as success")
	}
	_ = connection.Close()
	connection, err = dial(*address)
	if err != nil {
		return err
	}
	query := statusRequest("query-loss", "operation-loss", 8)
	responses, err = exchange(connection, query, 1)
	if err != nil || expectStatus(responses[0], "Accepted") != nil {
		return fmt.Errorf("status recovery after response loss: %w", err)
	}
	results = append(results, result("response-loss-status-recovery", "pass"))

	if err := post(*control, map[string]any{"kind": "restart"}); err != nil {
		return err
	}
	stale := routeRequest("PreparePostalRoute", "request-stale", "operation-stale", 7, 2, 7, false)
	responses, err = exchange(connection, stale, 1)
	if err != nil || expectStatus(responses[0], "Rejected") != nil {
		return fmt.Errorf("stale owner after restart: %w", err)
	}
	results = append(results, result("restart-stale-owner", "pass"))

	subscribe := subscribeRequest("subscribe-gap", 1, 0, 9)
	responses, err = exchange(connection, subscribe, 1)
	if err != nil || responses[0].MessageKind != "ObservationHistoryUnavailable" {
		return fmt.Errorf("unavailable replay gap: response=%+v err=%w", responses, err)
	}
	results = append(results, result("source-gap-reconciliation", "pass"))

	if *output != "" {
		content, marshalErr := json.MarshalIndent(results, "", "  ")
		if marshalErr != nil {
			return marshalErr
		}
		if err := os.WriteFile(*output, append(content, '\n'), 0o644); err != nil {
			return err
		}
	}
	fmt.Println("postal-tcp-v1 prepare clear duplicate conflict replay response-loss restart stale-owner capacity-one PASS")
	return nil
}

func dial(address string) (net.Conn, error) {
	return net.DialTimeout("tcp", address, 2*time.Second)
}

func exchange(connection net.Conn, request postalprotocol.Envelope, responseCount int) ([]postalprotocol.Envelope, error) {
	protocolConnection := postalprotocol.NewConnection(connection, 2*time.Second)
	if err := protocolConnection.Write(request); err != nil {
		return nil, err
	}
	responses := make([]postalprotocol.Envelope, 0, responseCount)
	for range responseCount {
		response, err := protocolConnection.Read()
		if err != nil {
			return nil, err
		}
		responses = append(responses, response)
	}
	return responses, nil
}

func routeRequest(kind, requestID, operationID string, ownerEpoch, deviceEpoch uint64, port uint16, exception bool) postalprotocol.Envelope {
	body := postalprotocol.RouteCommand{
		PostalSortCaseID: "aaaaaaaa-0000-0000-0000-000000000001",
		RouteIntentID:    "bbbbbbbb-0000-0000-0000-000000000001", CaseRevision: 4,
		PhysicalPort: port, ExceptionRoute: exception,
	}
	envelope, err := postalprotocol.NewEnvelope(kind, requestID, nil, &operationID, ownerEpoch, deviceEpoch, 0, body)
	if err != nil {
		panic(err)
	}
	return envelope
}

func statusRequest(requestID, operationID string, ownerEpoch uint64) postalprotocol.Envelope {
	envelope, err := postalprotocol.NewEnvelope(
		"GetPostalOperationStatus", requestID, nil, &operationID, ownerEpoch, 0, 0, struct{}{})
	if err != nil {
		panic(err)
	}
	return envelope
}

func subscribeRequest(requestID string, deviceEpoch, sequence, ownerEpoch uint64) postalprotocol.Envelope {
	body := postalprotocol.Subscribe{LastAppliedDeviceEpoch: deviceEpoch, LastAppliedSourceSequence: sequence}
	envelope, err := postalprotocol.NewEnvelope(
		"SubscribeObservations", requestID, nil, nil, ownerEpoch, deviceEpoch, sequence, body)
	if err != nil {
		panic(err)
	}
	return envelope
}

func expectStatus(envelope postalprotocol.Envelope, expected string) error {
	status, err := postalprotocol.DecodeBody[postalprotocol.Status](envelope)
	if err != nil {
		return err
	}
	if status.Status != expected {
		return fmt.Errorf("status=%s detail=%s, want %s", status.Status, status.Detail, expected)
	}
	return nil
}

func post(base string, value any) error {
	payload, err := json.Marshal(value)
	if err != nil {
		return err
	}
	client := &http.Client{Timeout: 2 * time.Second}
	response, err := client.Post(base+"/v1/actions", "application/json", bytes.NewReader(payload))
	if err != nil {
		return err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		return fmt.Errorf("control returned HTTP %d", response.StatusCode)
	}
	return nil
}

func result(name, status string) map[string]any {
	return map[string]any{"check": name, "status": status}
}
