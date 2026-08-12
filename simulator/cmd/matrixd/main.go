package main

import (
	"context"
	"flag"
	"fmt"
	"log"
	"os"
	"os/signal"
	"syscall"
	"time"

	"customs-postal-logistics/simulator/internal/matrixpeer"
)

func main() {
	if err := run(); err != nil {
		log.Printf("matrixd: %v", err)
		os.Exit(1)
	}
}

func run() error {
	listenAddress := flag.String("address", "127.0.0.1:19090", "plain TCP listen address")
	fragmentation := flag.String("fragmentation", "whole_frame", "whole_frame, single_byte, split_prefix, or coalesced")
	fault := flag.String("fault", "none", "typed stream fault to apply")
	delay := flag.Duration("delay", 50*time.Millisecond, "delay used by delayed delivery")
	messagePrefix := flag.String("message-prefix", "matrix-synthetic", "stable scenario message identity prefix")
	environment := flag.String("environment", "simulation", "must be simulation")
	flag.Parse()

	if *environment != "simulation" {
		return fmt.Errorf("environment %q rejected: Matrix simulator is non-production only", *environment)
	}
	server, err := matrixpeer.Listen(*listenAddress, matrixpeer.Scenario{
		Fragmentation: matrixpeer.Fragmentation(*fragmentation),
		Fault:         matrixpeer.Fault(*fault),
		Delay:         *delay,
		MessagePrefix: *messagePrefix,
	})
	if err != nil {
		return err
	}
	defer server.Close()
	log.Printf("ready address=%s", server.Addr())

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	<-ctx.Done()
	return server.Close()
}
