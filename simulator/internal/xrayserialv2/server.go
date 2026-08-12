package xrayserialv2

import (
	"errors"
	"io"
	"net"
	"sync"
)

type Server struct {
	listener net.Listener
	device   *Device
	mu       sync.Mutex
	clients  map[net.Conn]struct{}
	closed   chan struct{}
	once     sync.Once
	wait     sync.WaitGroup
	closeErr error
}

func Listen(address string, device *Device) (*Server, error) {
	listener, err := net.Listen("tcp", address)
	if err != nil {
		return nil, err
	}
	server := &Server{
		listener: listener,
		device:   device,
		clients:  make(map[net.Conn]struct{}),
		closed:   make(chan struct{}),
	}
	server.wait.Add(1)
	go server.accept()
	return server, nil
}

func (server *Server) Addr() net.Addr { return server.listener.Addr() }

func (server *Server) Close() error {
	server.once.Do(func() {
		close(server.closed)
		server.closeErr = server.listener.Close()
		server.mu.Lock()
		clients := make([]net.Conn, 0, len(server.clients))
		for client := range server.clients {
			clients = append(clients, client)
		}
		server.mu.Unlock()
		for _, client := range clients {
			_ = client.Close()
		}
		server.wait.Wait()
	})
	if errors.Is(server.closeErr, net.ErrClosed) {
		return nil
	}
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
		server.clients[connection] = struct{}{}
		server.mu.Unlock()
		server.wait.Add(1)
		go server.serve(connection)
	}
}

func (server *Server) serve(connection net.Conn) {
	defer server.wait.Done()
	defer func() {
		server.mu.Lock()
		delete(server.clients, connection)
		server.mu.Unlock()
		_ = connection.Close()
	}()
	for {
		request, err := Read(connection)
		if errors.Is(err, io.EOF) || errors.Is(err, net.ErrClosed) {
			return
		}
		if err != nil {
			return
		}
		response, drop := server.device.Apply(request)
		if drop {
			return
		}
		if err := Write(connection, response); err != nil {
			return
		}
	}
}
