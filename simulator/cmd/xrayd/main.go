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

	"customs-postal-logistics/simulator/internal/xrayserial"
)

func main() {
	if err := run(); err != nil {
		log.Printf("xrayd: %v", err)
		os.Exit(1)
	}
}

func run() error {
	version := flag.Int("version", 1, "synthetic serial contract version: 1 or 2")
	mode := flag.String("mode", "rs232", "synthetic serial profile: rs232 or rs485")
	address := flag.Uint("device-address", 17, "RS-485 synthetic device address")
	fault := flag.String("fault", "none", "typed fault to apply")
	delay := flag.Duration("delay", 50*time.Millisecond, "delay used by late responses")
	chunkBytes := flag.Int("chunk-bytes", 0, "maximum bytes per serial write; zero writes a full frame")
	environment := flag.String("environment", "simulation", "must be simulation")
	listenAddress := flag.String("listen-address", "127.0.0.1:17001", "v2 serial byte-bridge listen address")
	controlAddress := flag.String("control-address", "127.0.0.1:17002", "v2 non-production control listen address")
	flag.Parse()

	if *environment != "simulation" {
		return fmt.Errorf("environment %q rejected: x-ray simulator is non-production only", *environment)
	}
	if *version == 2 {
		return runV2(*listenAddress, *controlAddress)
	}
	if *version != 1 {
		return fmt.Errorf("unsupported x-ray contract version %d", *version)
	}
	profile := xrayserial.Profile{Mode: xrayserial.Mode(*mode), MaxPayload: 1024}
	if profile.Mode == xrayserial.RS485 {
		if *address > 255 {
			return fmt.Errorf("device address %d is out of range", *address)
		}
		profile.Address = byte(*address)
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	result := make(chan error, 1)
	go func() {
		result <- xrayserial.Serve(ctx, os.Stdin, os.Stdout, xrayserial.Config{
			Profile: profile, Fault: xrayserial.Fault(*fault), Delay: *delay, ChunkBytes: *chunkBytes,
		})
	}()
	select {
	case err := <-result:
		return err
	case <-ctx.Done():
		if err := os.Stdin.Close(); err != nil {
			return err
		}
		return <-result
	}
}
