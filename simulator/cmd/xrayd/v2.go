package main

import (
	"context"
	"errors"
	"net"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"customs-postal-logistics/simulator/internal/peerhttp"
	"customs-postal-logistics/simulator/internal/xrayserialv2"
)

func runV2(listenAddress, controlAddress string) error {
	device := xrayserialv2.NewDevice()
	server, err := xrayserialv2.Listen(listenAddress, device)
	if err != nil {
		return err
	}
	listener, err := net.Listen("tcp", controlAddress)
	if err != nil {
		_ = server.Close()
		return err
	}
	httpServer := &http.Server{
		Handler: v2Control{device: device}, ReadHeaderTimeout: 2 * time.Second,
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

type v2Control struct{ device *xrayserialv2.Device }

type v2ControlRequest struct {
	Kind string `json:"kind"`
}

func (control v2Control) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch {
	case request.Method == http.MethodGet && request.URL.Path == "/health/live":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "live"})
	case request.Method == http.MethodGet && request.URL.Path == "/health/ready":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]any{"status": "ready", "deviceEpoch": control.device.Epoch()})
	case request.Method == http.MethodPost && request.URL.Path == "/v2/actions":
		var input v2ControlRequest
		if err := peerhttp.DecodeJSON(response, request, &input); err != nil {
			peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": err.Error()})
			return
		}
		switch input.Kind {
		case "restart":
			peerhttp.WriteJSON(response, http.StatusOK, map[string]any{"status": "restarted", "deviceEpoch": control.device.Restart()})
		case "drop_next_response":
			control.device.DropNextResponse()
			peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "armed"})
		default:
			peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": "unknown_action"})
		}
	default:
		http.NotFound(response, request)
	}
}
