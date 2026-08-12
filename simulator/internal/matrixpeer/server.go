package matrixpeer

import (
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"slices"
	"sync"
	"time"
)

type Fragmentation string

const (
	WholeFrame  Fragmentation = "whole_frame"
	SingleByte  Fragmentation = "single_byte"
	SplitPrefix Fragmentation = "split_prefix"
	Coalesced   Fragmentation = "coalesced"
)

type Fault string

const (
	NoFault         Fault = "none"
	WrongLength     Fault = "wrong_length"
	UnsupportedKind Fault = "unsupported_kind"
	InvalidBody     Fault = "invalid_body"
	EarlyClose      Fault = "early_close"
	StalledFrame    Fault = "stalled_frame"
	Duplicate       Fault = "duplicate"
	Delayed         Fault = "delay"
	Reordered       Fault = "reorder"
	Uncorrelated    Fault = "uncorrelated"
)

type Scenario struct {
	Fragmentation Fragmentation
	Fault         Fault
	Delay         time.Duration
	MessagePrefix string
}

func (scenario Scenario) Validate() error {
	switch scenario.Fragmentation {
	case WholeFrame, SingleByte, SplitPrefix, Coalesced:
	default:
		return fmt.Errorf("unsupported Matrix fragmentation %q", scenario.Fragmentation)
	}
	switch scenario.Fault {
	case NoFault, WrongLength, UnsupportedKind, InvalidBody, EarlyClose,
		StalledFrame, Duplicate, Delayed, Reordered, Uncorrelated:
	default:
		return fmt.Errorf("unsupported Matrix fault %q", scenario.Fault)
	}
	if scenario.Delay < 0 {
		return errors.New("delay cannot be negative")
	}
	return nil
}

type Server struct {
	listener net.Listener
	scenario Scenario

	mu          sync.Mutex
	connections map[net.Conn]struct{}
	wait        sync.WaitGroup
	closed      chan struct{}
	closeOnce   sync.Once
	closeErr    error
}

func Listen(address string, scenario Scenario) (*Server, error) {
	if err := scenario.Validate(); err != nil {
		return nil, err
	}
	listener, err := net.Listen("tcp", address)
	if err != nil {
		return nil, err
	}
	server := &Server{
		listener:    listener,
		scenario:    scenario,
		connections: make(map[net.Conn]struct{}),
		closed:      make(chan struct{}),
	}
	server.wait.Add(1)
	go server.accept()
	return server, nil
}

func (server *Server) Addr() net.Addr { return server.listener.Addr() }

func (server *Server) Close() error {
	server.closeOnce.Do(func() {
		close(server.closed)
		server.closeErr = server.listener.Close()
		server.mu.Lock()
		connections := make([]net.Conn, 0, len(server.connections))
		for connection := range server.connections {
			connections = append(connections, connection)
		}
		server.mu.Unlock()
		for _, connection := range connections {
			_ = connection.Close()
		}
		server.wait.Wait()
		if errors.Is(server.closeErr, net.ErrClosed) {
			server.closeErr = nil
		}
	})
	return server.closeErr
}

func (server *Server) accept() {
	defer server.wait.Done()
	for {
		connection, err := server.listener.Accept()
		if err != nil {
			select {
			case <-server.closed:
				return
			default:
				continue
			}
		}
		server.mu.Lock()
		server.connections[connection] = struct{}{}
		server.mu.Unlock()
		server.wait.Add(1)
		go server.serve(connection)
	}
}

func (server *Server) serve(connection net.Conn) {
	defer server.wait.Done()
	defer func() {
		server.mu.Lock()
		delete(server.connections, connection)
		server.mu.Unlock()
		_ = connection.Close()
	}()

	_ = connection.SetReadDeadline(time.Now().Add(5 * time.Second))
	subscription, err := Read(connection)
	if err != nil || subscription.Kind != "subscribe" || !slices.Contains([]string{"decisions", "evidence"}, subscription.Role) {
		return
	}
	_ = connection.SetReadDeadline(time.Time{})
	if server.scenario.Fault == EarlyClose {
		return
	}
	if server.scenario.Fault == Delayed && server.scenario.Delay > 0 {
		timer := time.NewTimer(server.scenario.Delay)
		defer timer.Stop()
		select {
		case <-server.closed:
			return
		case <-timer.C:
		}
	}

	frames, err := server.frames(subscription.Role)
	if err != nil {
		return
	}
	_ = writeFrames(connection, frames, server.scenario)
}

func (server *Server) frames(role string) ([][]byte, error) {
	messages := roleMessages(role, server.scenario.MessagePrefix)
	switch server.scenario.Fault {
	case UnsupportedKind:
		messages[0].Kind = "synthetic-unsupported"
	case Uncorrelated:
		messages[0].CorrelationID = ""
	case Reordered:
		slices.Reverse(messages)
	case Duplicate:
		messages = append(messages, messages[0])
	}

	frames := make([][]byte, 0, len(messages))
	for _, message := range messages {
		frame, err := Encode(message)
		if err != nil {
			return nil, err
		}
		frames = append(frames, frame)
	}
	if server.scenario.Fault == InvalidBody {
		frames[0] = rawFrame([]byte(`{"version":"matrix-synthetic-v1","kind":"decision","messageId":"matrix-synthetic-bad","sourceTime":"2026-08-11T10:00:00Z","body":`))
	}
	if server.scenario.Fault == WrongLength {
		binary.BigEndian.PutUint32(frames[0][:4], MaxFrameBytes+1)
	}
	if server.scenario.Fault == StalledFrame {
		frames[0] = frames[0][:min(7, len(frames[0]))]
	}
	return frames, nil
}

func roleMessages(role, prefix string) []Envelope {
	if prefix == "" {
		prefix = "matrix-synthetic"
	}
	kind := "decision"
	body := []byte(`{"decision":"review","studyReference":"study-synthetic-001"}`)
	if role == "evidence" {
		kind = "evidence-reference"
		body = []byte(`{"reference":"synthetic-matrix-evidence-001","studyReference":"study-synthetic-001"}`)
	}
	return []Envelope{
		{
			Version: "matrix-synthetic-v1", Kind: kind, Role: role,
			MessageID: prefix + "-001", CorrelationID: "11111111111111111111111111111111",
			SourceTime: "2026-08-11T10:00:00Z", Body: body,
		},
		{
			Version: "matrix-synthetic-v1", Kind: kind, Role: role,
			MessageID: prefix + "-002", CorrelationID: "22222222222222222222222222222222",
			SourceTime: "2026-08-11T10:00:01Z", Body: body,
		},
	}
}

func writeFrames(writer io.Writer, frames [][]byte, scenario Scenario) error {
	if scenario.Fragmentation == Coalesced {
		var combined []byte
		for _, frame := range frames {
			combined = append(combined, frame...)
		}
		return writeAll(writer, combined)
	}
	for _, frame := range frames {
		switch scenario.Fragmentation {
		case WholeFrame:
			if err := writeAll(writer, frame); err != nil {
				return err
			}
		case SingleByte:
			for _, value := range frame {
				if err := writeAll(writer, []byte{value}); err != nil {
					return err
				}
			}
		case SplitPrefix:
			if err := writeAll(writer, frame[:2]); err != nil {
				return err
			}
			if err := writeAll(writer, frame[2:]); err != nil {
				return err
			}
		case Coalesced:
		}
	}
	return nil
}

func rawFrame(payload []byte) []byte {
	frame := make([]byte, 4+len(payload))
	binary.BigEndian.PutUint32(frame, uint32(len(payload)))
	copy(frame[4:], payload)
	return frame
}
