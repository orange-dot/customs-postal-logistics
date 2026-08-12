package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"customs-postal-logistics/simulator/internal/registrationpeer"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "registrationd:", err)
		os.Exit(1)
	}
}

func run() error {
	address := flag.String("listen-address", "127.0.0.1:18083", "HTTP listen address")
	mode := flag.String("mode", "clear", "scenario response mode")
	environment := flag.String("environment", "simulation", "must be simulation")
	flag.Parse()
	if *environment != "simulation" {
		return fmt.Errorf("environment %q rejected: registration peer is non-production only", *environment)
	}
	handler, err := registrationpeer.New(*mode)
	if err != nil {
		return err
	}
	server := &http.Server{
		Addr: *address, Handler: handler, ReadHeaderTimeout: 2 * time.Second,
		ReadTimeout: 5 * time.Second, WriteTimeout: 5 * time.Second, IdleTimeout: 10 * time.Second,
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	errorsChannel := make(chan error, 1)
	go func() {
		if serveErr := server.ListenAndServe(); serveErr != nil && !errors.Is(serveErr, http.ErrServerClosed) {
			errorsChannel <- serveErr
		}
	}()
	select {
	case <-ctx.Done():
	case err = <-errorsChannel:
	}
	shutdownContext, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	return errors.Join(err, server.Shutdown(shutdownContext))
}
