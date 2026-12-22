package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"customs-postal-logistics/simulator/internal/independentpeer"
	"customs-postal-logistics/simulator/internal/independentprotocol"
	"customs-postal-logistics/simulator/internal/peerhttp"
)

const (
	keyVariable      = "CPL_INDEPENDENT_CONTROL_TOKEN"
	minimumKeyLength = 32
)

type profile struct {
	ProfileID       string `json:"profileId"`
	Version         string `json:"version"`
	Environment     string `json:"environment"`
	Transport       string `json:"transport"`
	ContractVersion string `json:"contractVersion"`
	Authentication  struct {
		Principal string `json:"principal"`
	} `json:"authentication"`
	Heartbeat struct {
		IntervalMs int64 `json:"intervalMs"`
		TimeoutMs  int64 `json:"timeoutMs"`
	} `json:"heartbeat"`
	SourceAuthority string `json:"sourceAuthority"`
}

type action struct {
	Kind        string                            `json:"kind"`
	Statement   *independentpeer.StatementRequest `json:"statement,omitempty"`
	StatementID string                            `json:"statementId,omitempty"`
	Channel     string                            `json:"channel,omitempty"`
	Order       string                            `json:"order,omitempty"`
	Variant     string                            `json:"variant,omitempty"`
}

func main() {
	if err := run(); err != nil {
		log.Printf("independentcontrold: %v", err)
		os.Exit(1)
	}
}

func run() error {
	profilePath := flag.String("profile", "", "path to the synthetic independent-control profile")
	controlChannel := flag.String("control-channel-address", "127.0.0.1:0", "control channel listen address")
	dataChannel := flag.String("data-channel-address", "127.0.0.1:0", "data channel listen address")
	simulation := flag.String("simulation-address", "127.0.0.1:0", "non-production simulation control address")
	environment := flag.String("environment", "simulation", "must be simulation")
	flag.Parse()
	if *environment != "simulation" {
		return errors.New("independent control simulator is non-production only")
	}
	reviewed, err := loadProfile(*profilePath)
	if err != nil {
		return err
	}
	key := os.Getenv(keyVariable)
	if len(key) < minimumKeyLength {
		return errors.New(keyVariable + " must hold a per-run value of at least 32 characters")
	}
	peer := independentpeer.New(independentpeer.Config{
		SourceAuthority: reviewed.SourceAuthority, Principal: reviewed.Authentication.Principal,
		Key: []byte(key), PeerEpoch: 1,
		HeartbeatInterval: time.Duration(reviewed.Heartbeat.IntervalMs) * time.Millisecond,
		HeartbeatTimeout:  time.Duration(reviewed.Heartbeat.TimeoutMs) * time.Millisecond,
	})

	listeners := make([]net.Listener, 0, 3)
	defer func() {
		for _, listener := range listeners {
			_ = listener.Close()
		}
	}()
	for _, address := range []string{*controlChannel, *dataChannel, *simulation} {
		listener, err := net.Listen("tcp", address)
		if err != nil {
			return err
		}
		listeners = append(listeners, listener)
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	server := &http.Server{
		Handler: simulationHandler{peer: peer}, ReadHeaderTimeout: 2 * time.Second,
		ReadTimeout: 5 * time.Second, WriteTimeout: 5 * time.Second, IdleTimeout: 10 * time.Second,
	}
	results := make(chan error, 3)
	go func() { results <- peer.Serve(ctx, independentprotocol.ChannelControl, listeners[0]) }()
	go func() { results <- peer.Serve(ctx, independentprotocol.ChannelData, listeners[1]) }()
	go func() {
		if err := server.Serve(listeners[2]); !errors.Is(err, http.ErrServerClosed) {
			results <- err
			return
		}
		results <- nil
	}()

	// The gate reads this line to learn the ports the kernel selected.
	if err := json.NewEncoder(os.Stdout).Encode(map[string]string{
		"control": listeners[0].Addr().String(), "data": listeners[1].Addr().String(), "simulation": listeners[2].Addr().String(),
	}); err != nil {
		return err
	}

	pending := 3
	var failure error
	select {
	case <-ctx.Done():
	case failure = <-results:
		pending--
	}
	stop()
	shutdown, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	failure = errors.Join(failure, server.Shutdown(shutdown))
	for range pending {
		failure = errors.Join(failure, <-results)
	}
	return failure
}

func loadProfile(path string) (profile, error) {
	if path == "" {
		return profile{}, errors.New("profile is required")
	}
	content, err := os.ReadFile(path)
	if err != nil {
		return profile{}, err
	}
	var value profile
	if err := json.Unmarshal(content, &value); err != nil {
		return profile{}, err
	}
	if value.ProfileID != "synthetic-independent-control-v1" || value.Version != "1" ||
		value.Environment != "simulation" || value.Transport != "length-framed-tcp" ||
		value.ContractVersion != independentprotocol.ContractVersion ||
		value.Authentication.Principal == "" || value.SourceAuthority == "" ||
		value.Heartbeat.IntervalMs <= 0 || value.Heartbeat.TimeoutMs < 2*value.Heartbeat.IntervalMs {
		return profile{}, errors.New("profile is not the reviewed independent-control v1 contract")
	}
	return value, nil
}

type simulationHandler struct{ peer *independentpeer.Peer }

func (handler simulationHandler) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch request.Method + " " + request.URL.Path {
	case "GET /health/live":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "live"})
	case "GET /health/ready", "GET /v1/state":
		peerhttp.WriteJSON(response, http.StatusOK, handler.peer.State())
	case "POST /v1/actions":
		var requested action
		if err := peerhttp.DecodeJSON(response, request, &requested); err != nil {
			peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": err.Error()})
			return
		}
		if err := handler.apply(requested); err != nil {
			peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": err.Error()})
			return
		}
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "accepted"})
	default:
		http.NotFound(response, request)
	}
}

func (handler simulationHandler) apply(requested action) error {
	switch requested.Kind {
	case "issue_statement":
		if requested.Statement == nil {
			return independentpeer.ErrInvalidStatement
		}
		return handler.peer.Issue(*requested.Statement)
	case "hold_delivery":
		handler.peer.Hold()
		return nil
	case "release_delivery":
		return handler.peer.Release(requested.Order)
	case "redeliver_statement":
		return handler.peer.Redeliver(requested.StatementID)
	case "emit_identity_reuse":
		return handler.peer.EmitIdentityReuse(requested.StatementID)
	case "corrupt_next_statement":
		return handler.peer.CorruptNext(requested.Variant)
	case "reject_next_transfer":
		handler.peer.RejectNextTransfer()
		return nil
	case "drop_channel":
		return handler.peer.DropChannel(requested.Channel)
	case "restore_channel":
		return handler.peer.RestoreChannel(requested.Channel)
	case "silence_heartbeat":
		return handler.peer.SilenceHeartbeat(requested.Channel, true)
	case "resume_heartbeat":
		return handler.peer.SilenceHeartbeat(requested.Channel, false)
	default:
		return errors.New("unknown_action")
	}
}
