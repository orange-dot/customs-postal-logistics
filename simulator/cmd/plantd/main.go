package main

import (
	"context"
	"errors"
	"flag"
	"fmt"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"runtime"
	"syscall"
	"time"

	"customs-postal-logistics/simulator/internal/evidence"
	"customs-postal-logistics/simulator/internal/modbustcp"
	"customs-postal-logistics/simulator/internal/plant"
	"customs-postal-logistics/simulator/internal/spec"
)

func main() {
	if len(os.Args) > 1 && os.Args[1] == "healthcheck" {
		os.Exit(runHealthcheck(os.Args[2:]))
	}
	if err := run(); err != nil {
		log.Printf("plantd: %v", err)
		os.Exit(1)
	}
}

func run() error {
	profilePath := flag.String("profile", "", "path to the synthetic plant profile")
	scenarioPath := flag.String("scenario", "", "path to the resolved data-only scenario")
	runID := flag.String("run-id", "", "simulation run identifier")
	artifacts := flag.String("artifacts", "", "evidence bundle directory")
	modbusAddress := flag.String("modbus-address", "127.0.0.1:1502", "Modbus TCP listen address")
	controlAddress := flag.String("control-address", "127.0.0.1:18080", "non-production control listen address")
	environment := flag.String("environment", "simulation", "must be simulation")
	lane := flag.String("lane", "deterministic", "evidence lane label")
	integratedV2 := flag.Bool("integrated-v2", false, "serve the explicit integrated line v2 profile")
	integratedV3 := flag.Bool("integrated-v3", false, "serve the explicit integrated postal line v3 profile")
	flag.Parse()

	if *environment != "simulation" {
		return fmt.Errorf("environment %q rejected: simulator is non-production only", *environment)
	}
	if *integratedV2 && *integratedV3 {
		return fmt.Errorf("integrated v2 and v3 modes are mutually exclusive")
	}
	if *integratedV3 {
		if *profilePath == "" || *runID == "" {
			return fmt.Errorf("profile and run-id are required for integrated v3")
		}
		return runIntegratedV3(*profilePath, *runID, *modbusAddress, *controlAddress)
	}
	if *integratedV2 {
		if *profilePath == "" || *runID == "" {
			return fmt.Errorf("profile and run-id are required for integrated v2")
		}
		return runIntegratedV2(*profilePath, *runID, *modbusAddress, *controlAddress)
	}
	if *profilePath == "" || *scenarioPath == "" || *runID == "" || *artifacts == "" {
		return fmt.Errorf("profile, scenario, run-id, and artifacts are required")
	}
	profile, err := spec.LoadProfile(*profilePath)
	if err != nil {
		return err
	}
	scenario, err := spec.LoadScenario(*scenarioPath)
	if err != nil {
		return err
	}
	if scenario.ProfileID != profile.ProfileID {
		return fmt.Errorf("scenario profile %q does not match %q", scenario.ProfileID, profile.ProfileID)
	}
	writer, err := evidence.NewWriter(*artifacts, *runID, scenario, profile, *lane, runtime.Version())
	if err != nil {
		return err
	}
	engine := plant.New(profile, writer.Record)
	device := fieldDevice{engine: engine}
	modbusServer, err := modbustcp.Listen(*modbusAddress, profile.UnitID, device)
	if err != nil {
		_ = writer.Finalize(engine.Snapshot())
		return fmt.Errorf("listen Modbus TCP: %w", err)
	}

	controlListener, err := net.Listen("tcp", *controlAddress)
	if err != nil {
		_ = modbusServer.Close()
		_ = writer.Finalize(engine.Snapshot())
		return fmt.Errorf("listen control HTTP: %w", err)
	}
	control := newControlHandler(engine, modbusServer.DropConnections)
	httpServer := &http.Server{
		Handler:           control,
		ReadHeaderTimeout: 2 * time.Second,
		ReadTimeout:       5 * time.Second,
		WriteTimeout:      5 * time.Second,
		IdleTimeout:       10 * time.Second,
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	errorsChannel := make(chan error, 1)
	go func() {
		if serveErr := httpServer.Serve(controlListener); serveErr != nil && !errors.Is(serveErr, http.ErrServerClosed) {
			errorsChannel <- serveErr
		}
	}()
	if scenario.ClockMode == "wall" {
		go advanceWallClock(ctx, engine, profile.TickMS, errorsChannel)
	}
	control.ready.Store(true)
	log.Printf("ready run=%s scenario=%s modbus=%s control=%s clock=%s", *runID, scenario.ScenarioID, modbusServer.Addr(), controlListener.Addr(), scenario.ClockMode)

	select {
	case <-ctx.Done():
	case err = <-errorsChannel:
		stop()
	}

	control.ready.Store(false)
	shutdownContext, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	shutdownErr := httpServer.Shutdown(shutdownContext)
	modbusErr := modbusServer.Close()
	finalizeErr := writer.Finalize(engine.Snapshot())
	return errors.Join(err, shutdownErr, modbusErr, finalizeErr)
}

func advanceWallClock(ctx context.Context, engine *plant.Engine, tickMS int64, errorsChannel chan<- error) {
	ticker := time.NewTicker(time.Duration(tickMS) * time.Millisecond)
	defer ticker.Stop()
	for {
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
			if err := engine.Advance(tickMS, "wall-clock"); err != nil {
				select {
				case errorsChannel <- err:
				default:
				}
				return
			}
		}
	}
}

func runHealthcheck(arguments []string) int {
	flags := flag.NewFlagSet("healthcheck", flag.ContinueOnError)
	url := flags.String("url", "http://127.0.0.1:18080/health/ready", "readiness URL")
	if err := flags.Parse(arguments); err != nil {
		return 2
	}
	client := http.Client{Timeout: time.Second}
	response, err := client.Get(*url)
	if err != nil {
		return 1
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		return 1
	}
	return 0
}

type fieldDevice struct{ engine *plant.Engine }

func (device fieldDevice) Connected() bool { return device.engine.Connected() }

func (device fieldDevice) ReadCoils(address, quantity uint16, correlationID string) ([]bool, error) {
	values, err := device.engine.ReadCoils(address, quantity, correlationID)
	return values, mapDeviceError(err)
}

func (device fieldDevice) ReadDiscreteInputs(address, quantity uint16, correlationID string) ([]bool, error) {
	values, err := device.engine.ReadDiscreteInputs(address, quantity, correlationID)
	return values, mapDeviceError(err)
}

func (device fieldDevice) ReadHoldingRegisters(address, quantity uint16, correlationID string) ([]uint16, error) {
	values, err := device.engine.ReadHoldingRegisters(address, quantity, correlationID)
	return values, mapDeviceError(err)
}

func (device fieldDevice) ReadInputRegisters(address, quantity uint16, correlationID string) ([]uint16, error) {
	values, err := device.engine.ReadInputRegisters(address, quantity, correlationID)
	return values, mapDeviceError(err)
}

func (device fieldDevice) WriteCoil(address uint16, value bool, correlationID string) error {
	return mapDeviceError(device.engine.WriteCoil(address, value, correlationID))
}

func (device fieldDevice) WriteHoldingRegister(address, value uint16, correlationID string) error {
	return mapDeviceError(device.engine.WriteHoldingRegister(address, value, correlationID))
}

func mapDeviceError(err error) error {
	switch {
	case err == nil:
		return nil
	case errors.Is(err, plant.ErrDisconnected):
		return modbustcp.ErrDisconnected
	case errors.Is(err, plant.ErrIllegalAddress):
		return modbustcp.ErrIllegalAddress
	case errors.Is(err, plant.ErrIllegalValue):
		return modbustcp.ErrIllegalValue
	default:
		return modbustcp.ErrDeviceFailure
	}
}
