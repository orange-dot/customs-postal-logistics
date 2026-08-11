package matrixpeer

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
)

const MaxFrameBytes = 4096

type Envelope struct {
	Version       string          `json:"version"`
	Kind          string          `json:"kind"`
	Role          string          `json:"role,omitempty"`
	MessageID     string          `json:"messageId"`
	CorrelationID string          `json:"correlationId,omitempty"`
	SourceTime    string          `json:"sourceTime"`
	Body          json.RawMessage `json:"body"`
}

func Encode(envelope Envelope) ([]byte, error) {
	if err := Validate(envelope); err != nil {
		return nil, err
	}
	payload, err := json.Marshal(envelope)
	if err != nil {
		return nil, fmt.Errorf("encode Matrix envelope: %w", err)
	}
	if len(payload) > MaxFrameBytes {
		return nil, fmt.Errorf("Matrix envelope exceeds %d bytes", MaxFrameBytes)
	}
	frame := make([]byte, 4+len(payload))
	binary.BigEndian.PutUint32(frame, uint32(len(payload)))
	copy(frame[4:], payload)
	return frame, nil
}

func Write(writer io.Writer, envelope Envelope) error {
	frame, err := Encode(envelope)
	if err != nil {
		return err
	}
	return writeAll(writer, frame)
}

func Read(reader io.Reader) (Envelope, error) {
	var prefix [4]byte
	if _, err := io.ReadFull(reader, prefix[:]); err != nil {
		return Envelope{}, err
	}
	length := binary.BigEndian.Uint32(prefix[:])
	if length == 0 || length > MaxFrameBytes {
		return Envelope{}, fmt.Errorf("invalid Matrix frame length %d", length)
	}
	payload := make([]byte, length)
	if _, err := io.ReadFull(reader, payload); err != nil {
		return Envelope{}, err
	}
	decoder := json.NewDecoder(bytes.NewReader(payload))
	decoder.DisallowUnknownFields()
	var envelope Envelope
	if err := decoder.Decode(&envelope); err != nil {
		return Envelope{}, fmt.Errorf("decode Matrix envelope: %w", err)
	}
	var extra any
	if err := decoder.Decode(&extra); !errors.Is(err, io.EOF) {
		return Envelope{}, errors.New("Matrix envelope contains trailing data")
	}
	if err := Validate(envelope); err != nil {
		return Envelope{}, err
	}
	return envelope, nil
}

func Validate(envelope Envelope) error {
	if envelope.Version != "matrix-synthetic-v1" {
		return fmt.Errorf("unsupported Matrix envelope version %q", envelope.Version)
	}
	if envelope.Kind == "" || envelope.MessageID == "" || envelope.SourceTime == "" {
		return errors.New("Matrix envelope requires kind, message identity, and source time")
	}
	if len(envelope.Body) == 0 || !json.Valid(envelope.Body) {
		return errors.New("Matrix envelope body must be valid JSON")
	}
	return nil
}

func writeAll(writer io.Writer, value []byte) error {
	for len(value) > 0 {
		written, err := writer.Write(value)
		if err != nil {
			return err
		}
		if written == 0 {
			return io.ErrShortWrite
		}
		value = value[written:]
	}
	return nil
}
