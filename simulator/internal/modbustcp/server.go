package modbustcp

import (
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"sync"
	"sync/atomic"
	"time"
)

var (
	ErrIllegalAddress = errors.New("illegal data address")
	ErrIllegalValue   = errors.New("illegal data value")
	ErrDeviceFailure  = errors.New("server device failure")
	ErrDisconnected   = errors.New("device disconnected")
)

type Device interface {
	Connected() bool
	ReadCoils(address, quantity uint16, correlationID string) ([]bool, error)
	ReadDiscreteInputs(address, quantity uint16, correlationID string) ([]bool, error)
	ReadHoldingRegisters(address, quantity uint16, correlationID string) ([]uint16, error)
	ReadInputRegisters(address, quantity uint16, correlationID string) ([]uint16, error)
	WriteCoil(address uint16, value bool, correlationID string) error
	WriteHoldingRegister(address, value uint16, correlationID string) error
}

// MultiRegisterWriter is implemented only by profiles that define an atomic
// function-16 command block. V1 devices intentionally keep rejecting FC16.
type MultiRegisterWriter interface {
	WriteHoldingRegisters(address uint16, values []uint16, correlationID string) error
}

type Server struct {
	listener net.Listener
	unitID   uint8
	device   Device

	mu          sync.Mutex
	connections map[net.Conn]struct{}
	wait        sync.WaitGroup
	requestID   atomic.Uint64
	closed      chan struct{}
	closeOnce   sync.Once
	closeErr    error
}

func Listen(address string, unitID uint8, device Device) (*Server, error) {
	listener, err := net.Listen("tcp", address)
	if err != nil {
		return nil, err
	}
	server := &Server{
		listener: listener, unitID: unitID, device: device,
		connections: make(map[net.Conn]struct{}), closed: make(chan struct{}),
	}
	server.wait.Add(1)
	go server.accept()
	return server, nil
}

func (server *Server) Addr() net.Addr { return server.listener.Addr() }

func (server *Server) DropConnections() {
	server.mu.Lock()
	connections := make([]net.Conn, 0, len(server.connections))
	for connection := range server.connections {
		connections = append(connections, connection)
	}
	server.mu.Unlock()
	for _, connection := range connections {
		_ = connection.Close()
	}
}

func (server *Server) Close() error {
	server.closeOnce.Do(func() {
		close(server.closed)
		server.closeErr = server.listener.Close()
		server.DropConnections()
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
		if !server.device.Connected() {
			_ = connection.Close()
			continue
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

	header := make([]byte, 7)
	for {
		if !server.device.Connected() {
			return
		}
		_ = connection.SetDeadline(time.Now().Add(5 * time.Second))
		if _, err := io.ReadFull(connection, header); err != nil {
			return
		}
		if binary.BigEndian.Uint16(header[2:4]) != 0 || header[6] != server.unitID {
			return
		}
		length := binary.BigEndian.Uint16(header[4:6])
		if length < 2 || length > 254 {
			return
		}
		request := make([]byte, int(length)-1)
		if _, err := io.ReadFull(connection, request); err != nil {
			return
		}
		correlationID := fmt.Sprintf("modbus-%06d", server.requestID.Add(1))
		response, disconnect := server.handle(request, correlationID)
		if disconnect {
			return
		}
		binary.BigEndian.PutUint16(header[2:4], 0)
		binary.BigEndian.PutUint16(header[4:6], uint16(len(response)+1))
		if _, err := connection.Write(append(header, response...)); err != nil {
			return
		}
	}
}

func (server *Server) handle(request []byte, correlationID string) ([]byte, bool) {
	if len(request) == 0 {
		return nil, true
	}
	function := request[0]
	if function == 16 {
		return server.handleWriteMultipleRegisters(request, correlationID)
	}
	if len(request) != 5 {
		return exception(function, 3), false
	}
	address := binary.BigEndian.Uint16(request[1:3])
	value := binary.BigEndian.Uint16(request[3:5])

	switch function {
	case 1, 2:
		if value == 0 || value > 2_000 {
			return exception(function, 3), false
		}
		var (
			bits []bool
			err  error
		)
		if function == 1 {
			bits, err = server.device.ReadCoils(address, value, correlationID)
		} else {
			bits, err = server.device.ReadDiscreteInputs(address, value, correlationID)
		}
		if errors.Is(err, ErrDisconnected) {
			return nil, true
		}
		if err != nil {
			return exception(function, exceptionCode(err)), false
		}
		packed := packBits(bits)
		return append([]byte{function, byte(len(packed))}, packed...), false
	case 3, 4:
		if value == 0 || value > 125 {
			return exception(function, 3), false
		}
		var (
			registers []uint16
			err       error
		)
		if function == 3 {
			registers, err = server.device.ReadHoldingRegisters(address, value, correlationID)
		} else {
			registers, err = server.device.ReadInputRegisters(address, value, correlationID)
		}
		if errors.Is(err, ErrDisconnected) {
			return nil, true
		}
		if err != nil {
			return exception(function, exceptionCode(err)), false
		}
		response := make([]byte, 2+len(registers)*2)
		response[0] = function
		response[1] = byte(len(registers) * 2)
		for index, register := range registers {
			binary.BigEndian.PutUint16(response[2+index*2:], register)
		}
		return response, false
	case 5:
		var coil bool
		switch value {
		case 0x0000:
			coil = false
		case 0xff00:
			coil = true
		default:
			return exception(function, 3), false
		}
		err := server.device.WriteCoil(address, coil, correlationID)
		if errors.Is(err, ErrDisconnected) {
			return nil, true
		}
		if err != nil {
			return exception(function, exceptionCode(err)), false
		}
		return request, false
	case 6:
		err := server.device.WriteHoldingRegister(address, value, correlationID)
		if errors.Is(err, ErrDisconnected) {
			return nil, true
		}
		if err != nil {
			return exception(function, exceptionCode(err)), false
		}
		return request, false
	default:
		return exception(function, 1), false
	}
}

func (server *Server) handleWriteMultipleRegisters(request []byte, correlationID string) ([]byte, bool) {
	writer, ok := server.device.(MultiRegisterWriter)
	if !ok {
		return exception(16, 1), false
	}
	if len(request) < 6 {
		return exception(16, 3), false
	}
	address := binary.BigEndian.Uint16(request[1:3])
	quantity := binary.BigEndian.Uint16(request[3:5])
	byteCount := int(request[5])
	if quantity == 0 || quantity > 123 || byteCount != int(quantity)*2 || len(request) != 6+byteCount {
		return exception(16, 3), false
	}
	values := make([]uint16, quantity)
	for index := range values {
		values[index] = binary.BigEndian.Uint16(request[6+index*2:])
	}
	if err := writer.WriteHoldingRegisters(address, values, correlationID); errors.Is(err, ErrDisconnected) {
		return nil, true
	} else if err != nil {
		return exception(16, exceptionCode(err)), false
	}
	response := make([]byte, 5)
	response[0] = 16
	binary.BigEndian.PutUint16(response[1:3], address)
	binary.BigEndian.PutUint16(response[3:5], quantity)
	return response, false
}

func packBits(bits []bool) []byte {
	packed := make([]byte, (len(bits)+7)/8)
	for index, bit := range bits {
		if bit {
			packed[index/8] |= 1 << (index % 8)
		}
	}
	return packed
}

func exception(function, code byte) []byte { return []byte{function | 0x80, code} }

func exceptionCode(err error) byte {
	switch {
	case errors.Is(err, ErrIllegalAddress):
		return 2
	case errors.Is(err, ErrIllegalValue):
		return 3
	default:
		return 4
	}
}
