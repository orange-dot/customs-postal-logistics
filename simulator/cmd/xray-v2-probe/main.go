package main

import (
	"bytes"
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"net"
	"net/http"
	"os"
	"time"

	"customs-postal-logistics/simulator/internal/xrayserialv2"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "xray-v2-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	address := flag.String("address", "127.0.0.1:17001", "serial byte-bridge address")
	control := flag.String("control", "http://127.0.0.1:17002", "x-ray control base address")
	flag.Parse()
	request := xrayserialv2.Message{
		FrameKind: xrayserialv2.OperationRequest, OperationID: "probe-acquisition",
		PayloadHash: "probe-hash", LineOwnerEpoch: 7, OperationKind: xrayserialv2.Acquisition,
	}
	first, err := exchange(*address, request)
	if err != nil || first.Status != xrayserialv2.Completed {
		return fmt.Errorf("normal status=%s: %w", first.Status, err)
	}
	duplicate, err := exchange(*address, request)
	if err != nil || duplicate.Status != xrayserialv2.Completed {
		return fmt.Errorf("duplicate status=%s: %w", duplicate.Status, err)
	}
	conflicting := request
	conflicting.PayloadHash = "different"
	conflict, err := exchange(*address, conflicting)
	if err != nil || conflict.Status != xrayserialv2.OperationConflict {
		return fmt.Errorf("conflict status=%s: %w", conflict.Status, err)
	}
	if err := action(*control, "drop_next_response"); err != nil {
		return err
	}
	lost := request
	lost.OperationID = "probe-response-loss"
	_, _ = exchange(*address, lost)
	recovered, err := exchange(*address, xrayserialv2.Message{
		FrameKind: xrayserialv2.StatusRequest, OperationID: lost.OperationID,
		DeviceEpoch: first.DeviceEpoch, OperationKind: xrayserialv2.GetStatus,
	})
	if err != nil || recovered.Status != xrayserialv2.Completed {
		return fmt.Errorf("response-loss status=%s: %w", recovered.Status, err)
	}
	if err := action(*control, "restart"); err != nil {
		return err
	}
	unknown, err := exchange(*address, xrayserialv2.Message{
		FrameKind: xrayserialv2.StatusRequest, OperationID: lost.OperationID,
		DeviceEpoch: first.DeviceEpoch, OperationKind: xrayserialv2.GetStatus,
	})
	if err != nil || unknown.Status != xrayserialv2.OperationUnknownAfterRestart {
		return fmt.Errorf("restart status=%s: %w", unknown.Status, err)
	}
	fmt.Println("xray-v2 normal duplicate conflict response-loss restart PASS")
	return nil
}

func exchange(address string, request xrayserialv2.Message) (xrayserialv2.Message, error) {
	connection, err := net.DialTimeout("tcp", address, 2*time.Second)
	if err != nil {
		return xrayserialv2.Message{}, err
	}
	defer connection.Close()
	_ = connection.SetDeadline(time.Now().Add(2 * time.Second))
	if err := xrayserialv2.Write(connection, request); err != nil {
		return xrayserialv2.Message{}, err
	}
	return xrayserialv2.Read(connection)
}

func action(base, kind string) error {
	payload, _ := json.Marshal(map[string]string{"kind": kind})
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
	defer cancel()
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, base+"/v2/actions", bytes.NewReader(payload))
	if err != nil {
		return err
	}
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		return fmt.Errorf("control action %s returned %d", kind, response.StatusCode)
	}
	return nil
}
