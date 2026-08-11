package xrayserial

import (
	"context"
	"errors"
	"fmt"
	"io"
	"time"
)

type Fault string

const (
	NoFault             Fault = "none"
	Silence             Fault = "silence"
	CorruptFrame        Fault = "corrupt_frame"
	WrongIdentity       Fault = "wrong_identity"
	LateClear           Fault = "late_clear"
	DuplicateTransition Fault = "duplicate_transition"
	Disconnect          Fault = "disconnect"
	Busy                Fault = "busy"
	EquipmentFault      Fault = "device_fault"
)

type Config struct {
	Profile    Profile
	Fault      Fault
	Delay      time.Duration
	ChunkBytes int
}

func (config Config) Validate() error {
	if err := config.Profile.Validate(); err != nil {
		return err
	}
	if config.Delay < 0 {
		return errors.New("delay cannot be negative")
	}
	if config.ChunkBytes < 0 {
		return errors.New("chunk size cannot be negative")
	}
	switch config.Fault {
	case NoFault, Silence, CorruptFrame, WrongIdentity, LateClear,
		DuplicateTransition, Disconnect, Busy, EquipmentFault:
		return nil
	default:
		return fmt.Errorf("unsupported x-ray fault %q", config.Fault)
	}
}

func Serve(ctx context.Context, reader io.Reader, writer io.Writer, config Config) error {
	if err := config.Validate(); err != nil {
		return err
	}
	if err := writeMessages(ctx, writer, config, []Message{{Kind: Ready}}, false); err != nil {
		return err
	}

	var activeCorrelation string
	for {
		request, err := ReadFrame(reader, config.Profile)
		if err != nil {
			if errors.Is(err, io.EOF) || errors.Is(err, io.ErrClosedPipe) || ctx.Err() != nil {
				return nil
			}
			return err
		}
		if config.Fault == Disconnect {
			return nil
		}

		responses := make([]Message, 0, 3)
		switch request.Kind {
		case AcquireRequest:
			switch {
			case config.Fault == Busy || activeCorrelation != "":
				responses = append(responses, Message{Kind: DeviceBusy, CorrelationID: request.CorrelationID})
			case config.Fault == EquipmentFault:
				responses = append(responses, Message{Kind: DeviceFault, Code: "synthetic-device-fault"})
			default:
				activeCorrelation = request.CorrelationID
				responses = append(responses,
					Message{Kind: AcquisitionAccepted, CorrelationID: request.CorrelationID, StudyReference: request.StudyReference},
					Message{Kind: ItemDisplayed, CorrelationID: request.CorrelationID},
					Message{Kind: EvidenceReady, CorrelationID: request.CorrelationID, EvidenceReference: "synthetic-evidence-" + request.CorrelationID})
			}
		case ClearRequest:
			if activeCorrelation == "" || activeCorrelation != request.CorrelationID {
				responses = append(responses, Message{Kind: DeviceFault, Code: "correlation-mismatch"})
			} else {
				activeCorrelation = ""
				responses = append(responses, Message{Kind: ItemCleared, CorrelationID: request.CorrelationID})
			}
		default:
			responses = append(responses, Message{Kind: DeviceFault, Code: "unsupported-request-kind"})
		}

		if config.Fault == Silence {
			continue
		}
		if config.Fault == WrongIdentity && len(responses) > 0 && responses[0].CorrelationID != "" {
			responses[0].CorrelationID += "-mismatch"
		}
		if config.Fault == DuplicateTransition && len(responses) > 0 {
			responses = append(responses, responses[len(responses)-1])
		}
		late := config.Fault == LateClear && request.Kind == ClearRequest
		if err := writeMessages(ctx, writer, config, responses, late); err != nil {
			return err
		}
	}
}

func writeMessages(ctx context.Context, writer io.Writer, config Config, messages []Message, delayed bool) error {
	if delayed && config.Delay > 0 {
		timer := time.NewTimer(config.Delay)
		defer timer.Stop()
		select {
		case <-ctx.Done():
			return ctx.Err()
		case <-timer.C:
		}
	}
	for _, message := range messages {
		frame, err := EncodeFrame(config.Profile, message)
		if err != nil {
			return err
		}
		if config.Fault == CorruptFrame && message.Kind != Ready {
			frame[len(frame)-1] ^= 0xff
		}
		chunk := config.ChunkBytes
		if chunk <= 0 || chunk >= len(frame) {
			if err := writeAll(writer, frame); err != nil {
				return err
			}
			continue
		}
		for len(frame) > 0 {
			size := min(chunk, len(frame))
			if err := writeAll(writer, frame[:size]); err != nil {
				return err
			}
			frame = frame[size:]
		}
	}
	return nil
}
