package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"customs-postal-logistics/simulator/internal/integratedline"
	"customs-postal-logistics/simulator/internal/modbustcp"
	"customs-postal-logistics/simulator/internal/peerhttp"
)

type integratedProfileHeader struct {
	ProfileID string `json:"profileId"`
	Version   string `json:"version"`
	UnitID    uint8  `json:"unitId"`
}

func runIntegratedV2(profilePath, runID, modbusAddress, controlAddress string) error {
	profileBytes, err := os.ReadFile(profilePath)
	if err != nil {
		return err
	}
	var profile integratedProfileHeader
	if err := json.Unmarshal(profileBytes, &profile); err != nil {
		return err
	}
	if profile.ProfileID != "synthetic-integrated-line-v2" || profile.Version != "2" || profile.UnitID != 1 {
		return errors.New("profile is not the reviewed integrated line v2 contract")
	}
	device := integratedline.New()
	server, err := modbustcp.Listen(modbusAddress, profile.UnitID, device)
	if err != nil {
		return err
	}
	listener, err := net.Listen("tcp", controlAddress)
	if err != nil {
		_ = server.Close()
		return err
	}
	control := integratedControl{device: device, runID: runID, dropConnections: server.DropConnections}
	httpServer := &http.Server{
		Handler: control, ReadHeaderTimeout: 2 * time.Second,
		ReadTimeout: 5 * time.Second, WriteTimeout: 5 * time.Second, IdleTimeout: 10 * time.Second,
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	errorsChannel := make(chan error, 1)
	go func() {
		if serveErr := httpServer.Serve(listener); serveErr != nil && !errors.Is(serveErr, http.ErrServerClosed) {
			errorsChannel <- serveErr
		}
	}()
	select {
	case <-ctx.Done():
	case err = <-errorsChannel:
	}
	shutdownContext, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	return errors.Join(err, httpServer.Shutdown(shutdownContext), server.Close())
}

type integratedControl struct {
	device          *integratedline.Device
	runID           string
	dropConnections func()
}

type integratedAction struct {
	Kind      string                   `json:"kind"`
	Snapshot  *integratedline.Snapshot `json:"snapshot,omitempty"`
	Torn      *bool                    `json:"tornSnapshot,omitempty"`
	Uncertain *bool                    `json:"responseLoss,omitempty"`
	Connected *bool                    `json:"connected,omitempty"`
}

func (control integratedControl) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch {
	case request.Method == http.MethodGet && request.URL.Path == "/health/live":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "live"})
	case request.Method == http.MethodGet && request.URL.Path == "/health/ready":
		status := http.StatusOK
		if !control.device.Connected() {
			status = http.StatusServiceUnavailable
		}
		peerhttp.WriteJSON(response, status, map[string]string{"status": "ready", "runId": control.runID})
	case request.Method == http.MethodPost && request.URL.Path == "/v2/actions":
		var input integratedAction
		if err := peerhttp.DecodeJSON(response, request, &input); err != nil {
			peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": err.Error()})
			return
		}
		if err := control.apply(input); err != nil {
			peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": err.Error()})
			return
		}
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "accepted"})
	default:
		http.NotFound(response, request)
	}
}

func (control integratedControl) apply(input integratedAction) error {
	switch input.Kind {
	case "set_snapshot":
		if input.Snapshot == nil || input.Torn != nil || input.Uncertain != nil || input.Connected != nil {
			return errors.New("set_snapshot requires only snapshot")
		}
		return control.device.SetSnapshot(*input.Snapshot)
	case "set_faults":
		if input.Snapshot != nil || input.Torn == nil || input.Uncertain == nil || input.Connected != nil {
			return errors.New("set_faults requires tornSnapshot and responseLoss")
		}
		control.device.SetFaults(integratedline.Faults{TornSnapshot: *input.Torn, ResponseLoss: *input.Uncertain})
		return nil
	case "restart":
		if input.Snapshot != nil || input.Torn != nil || input.Uncertain != nil || input.Connected != nil {
			return errors.New("restart takes no payload")
		}
		control.device.Restart()
		return nil
	case "set_connection":
		if input.Snapshot != nil || input.Torn != nil || input.Uncertain != nil || input.Connected == nil {
			return errors.New("set_connection requires connected")
		}
		control.device.SetConnected(*input.Connected)
		if !*input.Connected {
			control.dropConnections()
		}
		return nil
	default:
		return fmt.Errorf("unknown integrated action %q", input.Kind)
	}
}
