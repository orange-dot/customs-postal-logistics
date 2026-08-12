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

	"customs-postal-logistics/simulator/internal/customspeer"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "customsd:", err)
		os.Exit(1)
	}
}

func run() error {
	address := flag.String("listen-address", "127.0.0.1:18084", "HTTP listen address")
	reader := flag.String("reader-credential", "reader-synthetic-proof", "simulation reader credential")
	remote := flag.String("remote-credential", "remote-synthetic-proof", "simulation remote-authority credential")
	manual := flag.String("manual-credential", "manual-synthetic-proof", "simulation manual-operator credential")
	environment := flag.String("environment", "simulation", "must be simulation")
	flag.Parse()
	if *environment != "simulation" {
		return fmt.Errorf("environment %q rejected: customs peer is non-production only", *environment)
	}
	handler, err := customspeer.New(customspeer.Credentials{Reader: *reader, Remote: *remote, Manual: *manual})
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
