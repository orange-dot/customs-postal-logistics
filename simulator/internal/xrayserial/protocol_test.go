package xrayserial

import (
	"bytes"
	"context"
	"net"
	"strings"
	"testing"
	"time"
)

func TestFramesRoundTripForBothProfiles(t *testing.T) {
	profiles := []Profile{
		{Mode: RS232, MaxPayload: 1024},
		{Mode: RS485, Address: 17, MaxPayload: 1024},
	}
	for _, profile := range profiles {
		t.Run(string(profile.Mode), func(t *testing.T) {
			message := Message{
				Kind:           AcquisitionAccepted,
				CorrelationID:  "corr-synthetic-001",
				StudyReference: "study-synthetic-001",
			}
			frame, err := EncodeFrame(profile, message)
			if err != nil {
				t.Fatal(err)
			}
			got, err := ReadFrame(bytes.NewReader(frame), profile)
			if err != nil {
				t.Fatal(err)
			}
			if got != message {
				t.Fatalf("round trip mismatch: got %#v, want %#v", got, message)
			}
		})
	}
}

func TestReadFrameRejectsCorruptionAndWrongAddress(t *testing.T) {
	profile := Profile{Mode: RS485, Address: 23, MaxPayload: 1024}
	frame, err := EncodeFrame(profile, Message{Kind: Ready})
	if err != nil {
		t.Fatal(err)
	}
	corrupt := append([]byte(nil), frame...)
	corrupt[len(corrupt)-1] ^= 0xff
	if _, err := ReadFrame(bytes.NewReader(corrupt), profile); err == nil || !strings.Contains(err.Error(), "checksum") {
		t.Fatalf("expected checksum error, got %v", err)
	}

	wrongAddress := append([]byte(nil), frame...)
	wrongAddress[3] = 24
	if _, err := ReadFrame(bytes.NewReader(wrongAddress), profile); err == nil || !strings.Contains(err.Error(), "address") {
		t.Fatalf("expected address error, got %v", err)
	}
}

func TestEmulatorSeparatesReadyAcquireEvidenceAndClear(t *testing.T) {
	for _, profile := range []Profile{
		{Mode: RS232, MaxPayload: 1024},
		{Mode: RS485, Address: 31, MaxPayload: 1024},
	} {
		t.Run(string(profile.Mode), func(t *testing.T) {
			client, device := net.Pipe()
			ctx, cancel := context.WithCancel(context.Background())
			done := make(chan error, 1)
			go func() {
				done <- Serve(ctx, device, device, Config{Profile: profile, Fault: NoFault, ChunkBytes: 1})
			}()
			defer func() {
				cancel()
				_ = client.Close()
				_ = device.Close()
				<-done
			}()

			assertKind(t, client, profile, Ready)
			acquire := Message{Kind: AcquireRequest, CorrelationID: "corr-synthetic-002", StudyReference: "study-synthetic-002"}
			if err := WriteFrame(client, profile, acquire); err != nil {
				t.Fatal(err)
			}
			assertKind(t, client, profile, AcquisitionAccepted)
			assertKind(t, client, profile, ItemDisplayed)
			evidence := assertKind(t, client, profile, EvidenceReady)
			if evidence.EvidenceReference == "" {
				t.Fatal("evidence transition has no reference")
			}
			if err := WriteFrame(client, profile, Message{Kind: ClearRequest, CorrelationID: acquire.CorrelationID}); err != nil {
				t.Fatal(err)
			}
			assertKind(t, client, profile, ItemCleared)
		})
	}
}

func TestEmulatorClosedFaults(t *testing.T) {
	tests := []struct {
		fault Fault
		kind  Kind
	}{
		{fault: Busy, kind: DeviceBusy},
		{fault: EquipmentFault, kind: DeviceFault},
		{fault: WrongIdentity, kind: AcquisitionAccepted},
		{fault: DuplicateTransition, kind: AcquisitionAccepted},
	}
	for _, test := range tests {
		t.Run(string(test.fault), func(t *testing.T) {
			profile := Profile{Mode: RS232, MaxPayload: 1024}
			client, device := net.Pipe()
			ctx, cancel := context.WithCancel(context.Background())
			done := make(chan error, 1)
			go func() {
				done <- Serve(ctx, device, device, Config{Profile: profile, Fault: test.fault})
			}()
			defer func() {
				cancel()
				_ = client.Close()
				_ = device.Close()
				<-done
			}()
			assertKind(t, client, profile, Ready)
			if err := WriteFrame(client, profile, Message{Kind: AcquireRequest, CorrelationID: "corr-synthetic-003", StudyReference: "study-synthetic-003"}); err != nil {
				t.Fatal(err)
			}
			message := assertKind(t, client, profile, test.kind)
			if test.fault == WrongIdentity && message.CorrelationID == "corr-synthetic-003" {
				t.Fatal("wrong-identity fault retained the requested correlation")
			}
		})
	}
}

func TestEmulatorCorruptSilenceDisconnectAndLateClear(t *testing.T) {
	profile := Profile{Mode: RS232, MaxPayload: 1024}

	t.Run("corrupt", func(t *testing.T) {
		client, stop := startEmulator(t, profile, Config{Profile: profile, Fault: CorruptFrame})
		defer stop()
		assertKind(t, client, profile, Ready)
		_ = WriteFrame(client, profile, Message{Kind: AcquireRequest, CorrelationID: "corr-synthetic-004", StudyReference: "study-synthetic-004"})
		if _, err := ReadFrame(client, profile); err == nil || !strings.Contains(err.Error(), "checksum") {
			t.Fatalf("expected corrupt frame, got %v", err)
		}
	})

	t.Run("silence", func(t *testing.T) {
		client, stop := startEmulator(t, profile, Config{Profile: profile, Fault: Silence})
		defer stop()
		assertKind(t, client, profile, Ready)
		_ = WriteFrame(client, profile, Message{Kind: AcquireRequest, CorrelationID: "corr-synthetic-005", StudyReference: "study-synthetic-005"})
		_ = client.SetReadDeadline(time.Now().Add(20 * time.Millisecond))
		if _, err := ReadFrame(client, profile); err == nil {
			t.Fatal("silent device unexpectedly replied")
		}
	})

	t.Run("disconnect", func(t *testing.T) {
		client, stop := startEmulator(t, profile, Config{Profile: profile, Fault: Disconnect})
		defer stop()
		assertKind(t, client, profile, Ready)
		_ = WriteFrame(client, profile, Message{Kind: AcquireRequest, CorrelationID: "corr-synthetic-006", StudyReference: "study-synthetic-006"})
		_ = client.SetReadDeadline(time.Now().Add(50 * time.Millisecond))
		if _, err := ReadFrame(client, profile); err == nil {
			t.Fatal("disconnected device unexpectedly replied")
		}
	})

	t.Run("late-clear", func(t *testing.T) {
		client, stop := startEmulator(t, profile, Config{Profile: profile, Fault: LateClear, Delay: 30 * time.Millisecond})
		defer stop()
		assertKind(t, client, profile, Ready)
		correlation := "corr-synthetic-007"
		_ = WriteFrame(client, profile, Message{Kind: AcquireRequest, CorrelationID: correlation, StudyReference: "study-synthetic-007"})
		assertKind(t, client, profile, AcquisitionAccepted)
		assertKind(t, client, profile, ItemDisplayed)
		assertKind(t, client, profile, EvidenceReady)
		_ = WriteFrame(client, profile, Message{Kind: ClearRequest, CorrelationID: correlation})
		started := time.Now()
		assertKind(t, client, profile, ItemCleared)
		if time.Since(started) < 20*time.Millisecond {
			t.Fatal("late clear arrived without the configured delay")
		}
	})
}

func startEmulator(t *testing.T, profile Profile, config Config) (net.Conn, func()) {
	t.Helper()
	client, device := net.Pipe()
	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() { done <- Serve(ctx, device, device, config) }()
	return client, func() {
		cancel()
		_ = client.Close()
		_ = device.Close()
		<-done
	}
}

func assertKind(t *testing.T, reader net.Conn, profile Profile, kind Kind) Message {
	t.Helper()
	_ = reader.SetReadDeadline(time.Now().Add(time.Second))
	message, err := ReadFrame(reader, profile)
	if err != nil {
		t.Fatal(err)
	}
	if message.Kind != kind {
		t.Fatalf("got kind 0x%02x, want 0x%02x", byte(message.Kind), byte(kind))
	}
	return message
}
