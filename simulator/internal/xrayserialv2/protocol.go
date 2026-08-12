package xrayserialv2

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"hash/crc32"
	"io"
	"slices"
)

const (
	FrameVersion = byte(2)
	MaxPayload   = 2048
	headerSize   = 7
	checksumSize = 4
)

var magic = [2]byte{'X', 'R'}

type FrameKind byte

const (
	OperationRequest FrameKind = 0x01
	StatusRequest    FrameKind = 0x02
	OperationResult  FrameKind = 0x81
)

type OperationKind string

const (
	Handoff     OperationKind = "handoff"
	Acquisition OperationKind = "acquisition"
	Clear       OperationKind = "clear"
	Return      OperationKind = "return"
	GetStatus   OperationKind = "get_status"
)

type Status string

const (
	Accepted                     Status = "accepted"
	Completed                    Status = "completed"
	NotSeen                      Status = "not_seen"
	OperationConflict            Status = "operation_conflict"
	OperationUnknownAfterRestart Status = "operation_unknown_after_restart"
	DeviceBusy                   Status = "device_busy"
	DeviceFault                  Status = "device_fault"
	ReturnReady                  Status = "return_ready"
	StaleOwnerEpoch              Status = "stale_owner_epoch"
)

type Message struct {
	FrameKind      FrameKind     `json:"-"`
	OperationID    string        `json:"operationId"`
	PayloadHash    string        `json:"payloadHash,omitempty"`
	DeviceEpoch    uint64        `json:"deviceEpoch,omitempty"`
	LineOwnerEpoch uint64        `json:"lineOwnerEpoch,omitempty"`
	OperationKind  OperationKind `json:"operationKind,omitempty"`
	Status         Status        `json:"status,omitempty"`
	Code           string        `json:"code,omitempty"`
}

func Write(writer io.Writer, message Message) error {
	frame, err := Encode(message)
	if err != nil {
		return err
	}
	for len(frame) > 0 {
		written, writeErr := writer.Write(frame)
		if writeErr != nil {
			return writeErr
		}
		if written == 0 {
			return io.ErrShortWrite
		}
		frame = frame[written:]
	}
	return nil
}

func Encode(message Message) ([]byte, error) {
	if err := validate(message); err != nil {
		return nil, err
	}
	payload, err := json.Marshal(message)
	if err != nil {
		return nil, err
	}
	if len(payload) > MaxPayload {
		return nil, errors.New("x-ray v2 payload exceeds limit")
	}
	frame := make([]byte, headerSize+len(payload)+checksumSize)
	copy(frame, magic[:])
	frame[2] = FrameVersion
	frame[3] = 0
	frame[4] = byte(message.FrameKind)
	binary.BigEndian.PutUint16(frame[5:7], uint16(len(payload)))
	copy(frame[headerSize:], payload)
	binary.BigEndian.PutUint32(frame[len(frame)-checksumSize:], crc32.ChecksumIEEE(frame[:len(frame)-checksumSize]))
	return frame, nil
}

func Read(reader io.Reader) (Message, error) {
	header := make([]byte, headerSize)
	if _, err := io.ReadFull(reader, header); err != nil {
		return Message{}, err
	}
	if !bytes.Equal(header[:2], magic[:]) || header[2] != FrameVersion || header[3] != 0 {
		return Message{}, errors.New("invalid x-ray v2 frame header")
	}
	length := int(binary.BigEndian.Uint16(header[5:7]))
	if length <= 0 || length > MaxPayload {
		return Message{}, errors.New("invalid x-ray v2 payload length")
	}
	tail := make([]byte, length+checksumSize)
	if _, err := io.ReadFull(reader, tail); err != nil {
		return Message{}, err
	}
	checksumInput := append(append(make([]byte, 0, headerSize+length), header...), tail[:length]...)
	if crc32.ChecksumIEEE(checksumInput) != binary.BigEndian.Uint32(tail[length:]) {
		return Message{}, errors.New("x-ray v2 checksum mismatch")
	}
	message := Message{FrameKind: FrameKind(header[4])}
	decoder := json.NewDecoder(bytes.NewReader(tail[:length]))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(&message); err != nil {
		return Message{}, fmt.Errorf("decode x-ray v2 payload: %w", err)
	}
	if err := decoder.Decode(&struct{}{}); !errors.Is(err, io.EOF) {
		return Message{}, errors.New("x-ray v2 payload contains trailing data")
	}
	if err := validate(message); err != nil {
		return Message{}, err
	}
	return message, nil
}

func validate(message Message) error {
	if message.OperationID == "" {
		return errors.New("x-ray operation identity is required")
	}
	switch message.FrameKind {
	case OperationRequest:
		if message.PayloadHash == "" || message.LineOwnerEpoch == 0 ||
			!slices.Contains([]OperationKind{Handoff, Acquisition, Clear, Return}, message.OperationKind) ||
			message.Status != "" || message.DeviceEpoch != 0 {
			return errors.New("invalid x-ray v2 operation request")
		}
	case StatusRequest:
		if message.OperationKind != GetStatus || message.DeviceEpoch == 0 || message.Status != "" {
			return errors.New("invalid x-ray v2 status request")
		}
	case OperationResult:
		if message.DeviceEpoch == 0 || message.Status == "" {
			return errors.New("invalid x-ray v2 operation result")
		}
	default:
		return errors.New("unsupported x-ray v2 frame kind")
	}
	return nil
}
