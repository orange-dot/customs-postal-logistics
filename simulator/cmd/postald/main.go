package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"customs-postal-logistics/simulator/internal/peerhttp"
	"customs-postal-logistics/simulator/internal/postaldevice"
	"customs-postal-logistics/simulator/internal/postalprotocol"
)

type profile struct {
	ProfileID                  string `json:"profileId"`
	Version                    string `json:"version"`
	Environment                string `json:"environment"`
	Transport                  string `json:"transport"`
	ObservationHistoryCapacity int    `json:"observationHistoryCapacity"`
	Capacity                   int    `json:"capacity"`
}

type controlAction struct {
	Kind        string                             `json:"kind"`
	Faults      *postaldevice.Faults               `json:"faults,omitempty"`
	Recognition *postaldevice.RecognitionInjection `json:"recognition,omitempty"`
}

func main() {
	if err := run(); err != nil {
		log.Printf("postald: %v", err)
		os.Exit(1)
	}
}

func run() error {
	profilePath := flag.String("profile", "", "path to synthetic postal equipment profile")
	address := flag.String("address", "127.0.0.1:19090", "postal TCP listen address")
	controlAddress := flag.String("control-address", "127.0.0.1:19091", "non-production control address")
	environment := flag.String("environment", "simulation", "must be simulation")
	flag.Parse()
	if *environment != "simulation" {
		return errors.New("postal simulator is non-production only")
	}
	if *profilePath == "" {
		return errors.New("profile is required")
	}
	if err := validateProfile(*profilePath); err != nil {
		return err
	}
	device := postaldevice.New()
	postalListener, err := net.Listen("tcp", *address)
	if err != nil {
		return err
	}
	controlListener, err := net.Listen("tcp", *controlAddress)
	if err != nil {
		_ = postalListener.Close()
		return err
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	errorsChannel := make(chan error, 2)
	go servePostal(ctx, postalListener, device, errorsChannel)
	server := &http.Server{
		Handler: controlHandler{device: device}, ReadHeaderTimeout: 2 * time.Second,
		ReadTimeout: 5 * time.Second, WriteTimeout: 5 * time.Second, IdleTimeout: 10 * time.Second,
	}
	go func() {
		if serveErr := server.Serve(controlListener); serveErr != nil && !errors.Is(serveErr, http.ErrServerClosed) {
			errorsChannel <- serveErr
		}
	}()
	log.Printf("ready postal=%s control=%s", postalListener.Addr(), controlListener.Addr())
	select {
	case <-ctx.Done():
	case err = <-errorsChannel:
	}
	stop()
	_ = postalListener.Close()
	shutdownContext, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	return errors.Join(err, server.Shutdown(shutdownContext))
}

func validateProfile(path string) error {
	content, err := os.ReadFile(path)
	if err != nil {
		return err
	}
	var value profile
	if err := json.Unmarshal(content, &value); err != nil {
		return err
	}
	if value.ProfileID != "synthetic-postal-equipment-v1" || value.Version != "1" ||
		value.Environment != "simulation" || value.Transport != "length-framed-tcp" ||
		value.ObservationHistoryCapacity != 32 || value.Capacity != 1 {
		return errors.New("profile is not the reviewed Postal Equipment v1 contract")
	}
	return nil
}

func servePostal(ctx context.Context, listener net.Listener, device *postaldevice.Device, errorsChannel chan<- error) {
	for {
		connection, err := listener.Accept()
		if err != nil {
			select {
			case <-ctx.Done():
				return
			default:
				errorsChannel <- err
				return
			}
		}
		go serveConnection(connection, device)
	}
}

func serveConnection(raw net.Conn, device *postaldevice.Device) {
	defer raw.Close()
	connection := postalprotocol.NewConnection(raw, 2*time.Second)
	for {
		request, err := connection.Read()
		if err != nil {
			log.Printf("postal connection read rejected: %v", err)
			return
		}
		result, err := device.Handle(request)
		if err != nil {
			log.Printf("postal request %s rejected: %v", request.RequestMessageID, err)
			return
		}
		if result.DropResponse {
			return
		}
		for _, response := range result.Responses {
			if err := connection.Write(response); err != nil {
				log.Printf("postal response %s failed: %v", response.RequestMessageID, err)
				return
			}
		}
	}
}

type controlHandler struct{ device *postaldevice.Device }

func (handler controlHandler) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch {
	case request.Method == http.MethodGet && request.URL.Path == "/health/live":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "live"})
	case request.Method == http.MethodGet && request.URL.Path == "/health/ready":
		peerhttp.WriteJSON(response, http.StatusOK, handler.device.Snapshot())
	case request.Method == http.MethodGet && request.URL.Path == "/v1/state":
		peerhttp.WriteJSON(response, http.StatusOK, handler.device.Snapshot())
	case request.Method == http.MethodPost && request.URL.Path == "/v1/actions":
		var action controlAction
		if err := peerhttp.DecodeJSON(response, request, &action); err != nil {
			peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": err.Error()})
			return
		}
		switch action.Kind {
		case "restart":
			if action.Faults != nil || action.Recognition != nil {
				peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": "restart takes no payload"})
				return
			}
			handler.device.Restart()
		case "set_faults":
			if action.Faults == nil || action.Recognition != nil {
				peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": "set_faults requires only faults"})
				return
			}
			handler.device.SetFaults(*action.Faults)
		case "inject_recognition":
			if action.Recognition == nil || action.Faults != nil {
				peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": "inject_recognition requires only recognition"})
				return
			}
			observation, err := handler.device.InjectRecognition(*action.Recognition)
			if err != nil {
				peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": err.Error()})
				return
			}
			peerhttp.WriteJSON(response, http.StatusOK, observation)
			return
		default:
			peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": fmt.Sprintf("unknown action %q", action.Kind)})
			return
		}
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "accepted"})
	default:
		http.NotFound(response, request)
	}
}
