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

	"customs-postal-logistics/simulator/internal/integratedlinev3"
	"customs-postal-logistics/simulator/internal/modbustcp"
	"customs-postal-logistics/simulator/internal/peerhttp"
)

type integratedV3ProfileHeader struct {
	ProfileID      string `json:"profileId"`
	Version        string `json:"version"`
	UnitID         uint8  `json:"unitId"`
	ExtendsProfile string `json:"extendsProfile"`
	TopologyDigest string `json:"topologyDigest"`
}

func runIntegratedV3(profilePath, runID, modbusAddress, controlAddress string) error {
	profileBytes, err := os.ReadFile(profilePath)
	if err != nil {
		return err
	}
	var profile integratedV3ProfileHeader
	if err := json.Unmarshal(profileBytes, &profile); err != nil {
		return err
	}
	if profile.ProfileID != "synthetic-integrated-postal-line-v3" || profile.Version != "3" ||
		profile.UnitID != 1 || profile.ExtendsProfile != "synthetic-integrated-line-v2" || len(profile.TopologyDigest) != 64 {
		return errors.New("profile is not the reviewed integrated postal line v3 contract")
	}
	device := integratedlinev3.New()
	server, err := modbustcp.Listen(modbusAddress, profile.UnitID, device)
	if err != nil {
		return err
	}
	listener, err := net.Listen("tcp", controlAddress)
	if err != nil {
		_ = server.Close()
		return err
	}
	control := integratedV3Control{device: device, runID: runID, dropConnections: server.DropConnections}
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

type integratedV3Control struct {
	device          *integratedlinev3.Device
	runID           string
	dropConnections func()
}

type integratedV3Action struct {
	Kind           string                   `json:"kind"`
	Faults         *integratedlinev3.Faults `json:"faults,omitempty"`
	OccupancyCount *uint16                  `json:"occupancyCount,omitempty"`
	Connected      *bool                    `json:"connected,omitempty"`
}

func (control integratedV3Control) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch {
	case request.Method == http.MethodGet && request.URL.Path == "/health/live":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "live"})
	case request.Method == http.MethodGet && request.URL.Path == "/health/ready":
		status := http.StatusOK
		if !control.device.Connected() {
			status = http.StatusServiceUnavailable
		}
		peerhttp.WriteJSON(response, status, map[string]string{"status": "ready", "runId": control.runID})
	case request.Method == http.MethodGet && request.URL.Path == "/v3/state":
		peerhttp.WriteJSON(response, http.StatusOK, control.device.Snapshot())
	case request.Method == http.MethodPost && request.URL.Path == "/v3/actions":
		var input integratedV3Action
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

func (control integratedV3Control) apply(input integratedV3Action) error {
	switch input.Kind {
	case "set_faults":
		if input.Faults == nil || input.OccupancyCount != nil || input.Connected != nil {
			return errors.New("set_faults requires only faults")
		}
		control.device.SetFaults(*input.Faults)
	case "set_postal_occupancy":
		if input.OccupancyCount == nil || input.Faults != nil || input.Connected != nil {
			return errors.New("set_postal_occupancy requires only occupancyCount")
		}
		control.device.SetPostalOccupancy(*input.OccupancyCount)
	case "restart":
		if input.Faults != nil || input.OccupancyCount != nil || input.Connected != nil {
			return errors.New("restart takes no payload")
		}
		control.device.Restart()
	case "set_connection":
		if input.Connected == nil || input.Faults != nil || input.OccupancyCount != nil {
			return errors.New("set_connection requires only connected")
		}
		control.device.SetConnected(*input.Connected)
		if !*input.Connected {
			control.dropConnections()
		}
	default:
		return fmt.Errorf("unknown integrated v3 action %q", input.Kind)
	}
	return nil
}
