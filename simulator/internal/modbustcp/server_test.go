package modbustcp

import (
	"encoding/binary"
	"io"
	"net"
	"slices"
	"sync/atomic"
	"testing"
	"time"
)

type testDevice struct {
	connected atomic.Bool
	coils     []bool
	discrete  []bool
	holding   []uint16
	inputs    []uint16
}

type multiWriteDevice struct{ *testDevice }

func (device multiWriteDevice) WriteHoldingRegisters(address uint16, values []uint16, _ string) error {
	if int(address)+len(values) > len(device.holding) {
		return ErrIllegalAddress
	}
	copy(device.holding[int(address):], values)
	return nil
}

func (device *testDevice) Connected() bool { return device.connected.Load() }

func (device *testDevice) ReadCoils(address, quantity uint16, _ string) ([]bool, error) {
	return slice(device.coils, address, quantity)
}

func (device *testDevice) ReadDiscreteInputs(address, quantity uint16, _ string) ([]bool, error) {
	return slice(device.discrete, address, quantity)
}

func (device *testDevice) ReadHoldingRegisters(address, quantity uint16, _ string) ([]uint16, error) {
	return slice(device.holding, address, quantity)
}

func (device *testDevice) ReadInputRegisters(address, quantity uint16, _ string) ([]uint16, error) {
	return slice(device.inputs, address, quantity)
}

func (device *testDevice) WriteCoil(address uint16, value bool, _ string) error {
	if int(address) >= len(device.coils) {
		return ErrIllegalAddress
	}
	device.coils[address] = value
	return nil
}

func (device *testDevice) WriteHoldingRegister(address, value uint16, _ string) error {
	if int(address) >= len(device.holding) {
		return ErrIllegalAddress
	}
	device.holding[address] = value
	return nil
}

func slice[T any](values []T, address, quantity uint16) ([]T, error) {
	if quantity == 0 || int(address)+int(quantity) > len(values) {
		return nil, ErrIllegalAddress
	}
	return slices.Clone(values[int(address) : int(address)+int(quantity)]), nil
}

func TestServerReadsAndWritesSelectedFunctions(t *testing.T) {
	device := newTestDevice(make([]bool, 2), []bool{true, false, true}, make([]uint16, 1), []uint16{1, 2, 3})
	server, err := Listen("127.0.0.1:0", 1, device)
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()

	connection, err := net.Dial("tcp", server.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer connection.Close()

	response := exchange(t, connection, []byte{5, 0, 0, 0xff, 0})
	if !slices.Equal(response, []byte{5, 0, 0, 0xff, 0}) || !device.coils[0] {
		t.Fatalf("write response %v, coil %v", response, device.coils[0])
	}
	response = exchange(t, connection, []byte{2, 0, 0, 0, 3})
	if !slices.Equal(response, []byte{2, 1, 5}) {
		t.Fatalf("read bits response %v", response)
	}
	response = exchange(t, connection, []byte{4, 0, 0, 0, 3})
	if !slices.Equal(response, []byte{4, 6, 0, 1, 0, 2, 0, 3}) {
		t.Fatalf("read registers response %v", response)
	}
}

func TestServerReturnsBoundedExceptions(t *testing.T) {
	device := newTestDevice(make([]bool, 1), make([]bool, 1), make([]uint16, 1), make([]uint16, 1))
	server, err := Listen("127.0.0.1:0", 1, device)
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	connection, err := net.Dial("tcp", server.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer connection.Close()

	if response := exchange(t, connection, []byte{4, 0, 9, 0, 1}); !slices.Equal(response, []byte{0x84, 2}) {
		t.Fatalf("address exception %v", response)
	}
	if response := exchange(t, connection, []byte{16, 0, 0, 0, 1}); !slices.Equal(response, []byte{0x90, 1}) {
		t.Fatalf("function exception %v", response)
	}
}

func TestServerWritesAtomicFunction16OnlyForV2Device(t *testing.T) {
	legacy := newTestDevice(nil, nil, make([]uint16, 4), nil)
	legacyServer := &Server{unitID: 1, device: legacy}
	request := []byte{16, 0, 0, 0, 2, 4, 0, 7, 0, 8}
	response, _ := legacyServer.handle(request, "legacy")
	if !slices.Equal(response, []byte{0x90, 1}) {
		t.Fatalf("legacy FC16 response %v", response)
	}

	v2 := multiWriteDevice{newTestDevice(nil, nil, make([]uint16, 4), nil)}
	v2Server := &Server{unitID: 1, device: v2}
	response, _ = v2Server.handle(request, "v2")
	if !slices.Equal(response, []byte{16, 0, 0, 0, 2}) || !slices.Equal(v2.holding[:2], []uint16{7, 8}) {
		t.Fatalf("v2 FC16 response=%v registers=%v", response, v2.holding)
	}
}

func TestServerClosesMalformedOrDisconnectedConnection(t *testing.T) {
	device := newTestDevice(make([]bool, 1), nil, nil, nil)
	server, err := Listen("127.0.0.1:0", 1, device)
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	connection, err := net.Dial("tcp", server.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	header := []byte{0, 1, 0, 1, 0, 6, 1}
	if _, err := connection.Write(append(header, []byte{1, 0, 0, 0, 1}...)); err != nil {
		t.Fatal(err)
	}
	_ = connection.SetReadDeadline(time.Now().Add(time.Second))
	buffer := make([]byte, 1)
	if _, err := connection.Read(buffer); err == nil {
		t.Fatal("malformed protocol identifier did not close connection")
	}
	_ = connection.Close()

	connection, err = net.Dial("tcp", server.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	device.connected.Store(false)
	server.DropConnections()
	_ = connection.SetReadDeadline(time.Now().Add(time.Second))
	if _, err := connection.Read(buffer); err == nil {
		t.Fatal("disconnected device left connection open")
	}
	_ = connection.Close()
}

func TestServerCloseIsIdempotent(t *testing.T) {
	server, err := Listen("127.0.0.1:0", 1, newTestDevice(nil, nil, nil, nil))
	if err != nil {
		t.Fatal(err)
	}
	if err := server.Close(); err != nil {
		t.Fatal(err)
	}
	if err := server.Close(); err != nil {
		t.Fatal(err)
	}
}

func FuzzRequestHandlerNeverPanics(f *testing.F) {
	f.Add([]byte{1, 0, 0, 0, 1})
	f.Add([]byte{5, 0, 0, 0xff, 0})
	f.Add([]byte{0xff})
	f.Fuzz(func(t *testing.T, request []byte) {
		if len(request) > 260 {
			t.Skip()
		}
		device := newTestDevice(
			make([]bool, 2), make([]bool, 7),
			make([]uint16, 1), make([]uint16, 3),
		)
		server := &Server{unitID: 1, device: device}
		_, _ = server.handle(request, "fuzz")
	})
}

func newTestDevice(coils, discrete []bool, holding, inputs []uint16) *testDevice {
	device := &testDevice{coils: coils, discrete: discrete, holding: holding, inputs: inputs}
	device.connected.Store(true)
	return device
}

func exchange(t *testing.T, connection net.Conn, request []byte) []byte {
	t.Helper()
	header := []byte{0, 1, 0, 0, 0, byte(len(request) + 1), 1}
	if _, err := connection.Write(append(header, request...)); err != nil {
		t.Fatal(err)
	}
	responseHeader := make([]byte, 7)
	if _, err := io.ReadFull(connection, responseHeader); err != nil {
		t.Fatal(err)
	}
	length := int(binary.BigEndian.Uint16(responseHeader[4:6])) - 1
	response := make([]byte, length)
	if _, err := io.ReadFull(connection, response); err != nil {
		t.Fatal(err)
	}
	return response
}
