package xrayserial

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"hash/crc32"
	"io"
)

const (
	frameVersion = 1
	headerSize   = 7
	checksumSize = 4
)

var frameMagic = [2]byte{'X', 'R'}

type Mode string

const (
	RS232 Mode = "rs232"
	RS485 Mode = "rs485"
)

type Kind byte

const (
	AcquireRequest      Kind = 0x01
	ClearRequest        Kind = 0x02
	Ready               Kind = 0x81
	AcquisitionAccepted Kind = 0x82
	ItemDisplayed       Kind = 0x83
	EvidenceReady       Kind = 0x84
	ItemCleared         Kind = 0x85
	DeviceBusy          Kind = 0xc1
	DeviceFault         Kind = 0xc2
)

type Profile struct {
	Mode       Mode
	Address    byte
	MaxPayload int
}

func (profile Profile) Validate() error {
	if profile.MaxPayload <= 0 || profile.MaxPayload > 4096 {
		return fmt.Errorf("max payload must be between 1 and 4096 bytes")
	}
	switch profile.Mode {
	case RS232:
		if profile.Address != 0 {
			return fmt.Errorf("RS-232 profile address must be zero")
		}
	case RS485:
		if profile.Address == 0 || profile.Address > 247 {
			return fmt.Errorf("RS-485 profile address must be between 1 and 247")
		}
	default:
		return fmt.Errorf("unsupported serial mode %q", profile.Mode)
	}
	return nil
}

type Message struct {
	Kind              Kind   `json:"-"`
	CorrelationID     string `json:"correlationId,omitempty"`
	StudyReference    string `json:"studyReference,omitempty"`
	EvidenceReference string `json:"evidenceReference,omitempty"`
	Code              string `json:"code,omitempty"`
}

func EncodeFrame(profile Profile, message Message) ([]byte, error) {
	if err := profile.Validate(); err != nil {
		return nil, err
	}
	if err := validateMessage(message); err != nil {
		return nil, err
	}
	payload, err := json.Marshal(message)
	if err != nil {
		return nil, fmt.Errorf("encode payload: %w", err)
	}
	if len(payload) > profile.MaxPayload {
		return nil, fmt.Errorf("payload exceeds %d bytes", profile.MaxPayload)
	}

	frame := make([]byte, headerSize+len(payload)+checksumSize)
	copy(frame, frameMagic[:])
	frame[2] = frameVersion
	frame[3] = profile.Address
	frame[4] = byte(message.Kind)
	binary.BigEndian.PutUint16(frame[5:7], uint16(len(payload)))
	copy(frame[headerSize:], payload)
	binary.BigEndian.PutUint32(frame[len(frame)-checksumSize:], crc32.ChecksumIEEE(frame[:len(frame)-checksumSize]))
	return frame, nil
}

func WriteFrame(writer io.Writer, profile Profile, message Message) error {
	frame, err := EncodeFrame(profile, message)
	if err != nil {
		return err
	}
	return writeAll(writer, frame)
}

func ReadFrame(reader io.Reader, profile Profile) (Message, error) {
	if err := profile.Validate(); err != nil {
		return Message{}, err
	}
	header := make([]byte, headerSize)
	if _, err := io.ReadFull(reader, header); err != nil {
		return Message{}, err
	}
	if !bytes.Equal(header[:2], frameMagic[:]) {
		return Message{}, errors.New("invalid frame magic")
	}
	if header[2] != frameVersion {
		return Message{}, fmt.Errorf("unsupported frame version %d", header[2])
	}
	if header[3] != profile.Address {
		return Message{}, fmt.Errorf("unexpected device address %d", header[3])
	}
	payloadLength := int(binary.BigEndian.Uint16(header[5:7]))
	if payloadLength > profile.MaxPayload {
		return Message{}, fmt.Errorf("payload length %d exceeds limit", payloadLength)
	}
	tail := make([]byte, payloadLength+checksumSize)
	if _, err := io.ReadFull(reader, tail); err != nil {
		return Message{}, err
	}
	checksumInput := append(append(make([]byte, 0, headerSize+payloadLength), header...), tail[:payloadLength]...)
	wantChecksum := binary.BigEndian.Uint32(tail[payloadLength:])
	if got := crc32.ChecksumIEEE(checksumInput); got != wantChecksum {
		return Message{}, errors.New("frame checksum mismatch")
	}

	message := Message{Kind: Kind(header[4])}
	decoder := json.NewDecoder(bytes.NewReader(tail[:payloadLength]))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(&message); err != nil {
		return Message{}, fmt.Errorf("decode payload: %w", err)
	}
	var extra any
	if err := decoder.Decode(&extra); !errors.Is(err, io.EOF) {
		return Message{}, errors.New("payload contains trailing data")
	}
	if err := validateMessage(message); err != nil {
		return Message{}, err
	}
	return message, nil
}

func validateMessage(message Message) error {
	switch message.Kind {
	case AcquireRequest, AcquisitionAccepted:
		if message.CorrelationID == "" || message.StudyReference == "" {
			return errors.New("acquisition message requires correlation and study references")
		}
	case ClearRequest, ItemDisplayed, ItemCleared:
		if message.CorrelationID == "" {
			return errors.New("message requires a correlation identity")
		}
	case EvidenceReady:
		if message.CorrelationID == "" || message.EvidenceReference == "" {
			return errors.New("evidence message requires correlation and evidence references")
		}
	case DeviceFault:
		if message.Code == "" {
			return errors.New("device fault requires a code")
		}
	case Ready, DeviceBusy:
	default:
		return fmt.Errorf("unsupported message kind 0x%02x", byte(message.Kind))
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
