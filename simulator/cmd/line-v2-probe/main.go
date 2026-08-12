package main

import (
	"bytes"
	"encoding/binary"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"time"

	"customs-postal-logistics/simulator/internal/integratedline"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "line-v2-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	address := flag.String("address", "127.0.0.1:1502", "integrated Modbus address")
	control := flag.String("control", "http://127.0.0.1:18080", "plant control base address")
	flag.Parse()
	client, err := dial(*address)
	if err != nil {
		return err
	}
	defer func() { _ = client.close() }()
	if err := client.write(command(7, 1, 11, 21, integratedline.DP2Release)); err != nil {
		return err
	}
	ack, err := client.read(integratedline.AckStart, integratedline.AckRegisters)
	if err != nil || integratedline.CommandStatus(ack[8]) != integratedline.StatusAccepted {
		return fmt.Errorf("normal ack=%v: %w", ack, err)
	}
	if err := client.write(command(6, 2, 12, 22, integratedline.DP2Hold)); err != nil {
		return err
	}
	ack, err = client.read(integratedline.AckStart, integratedline.AckRegisters)
	if err != nil || integratedline.CommandStatus(ack[8]) != integratedline.StatusStaleEpoch {
		return fmt.Errorf("stale epoch ack=%v: %w", ack, err)
	}
	if err := post(*control, map[string]any{
		"kind": "set_snapshot",
		"snapshot": integratedline.Snapshot{
			Epoch: 2, Sequence: 4, SourceRevision: 9, FreshnessMS: 10,
			CandidateHashes: []uint64{1, 2, 3, 4, 5}, CandidateOverflow: true,
			DP2OccupancyCount: 2, DP2OccupancyCoherent: false,
		},
	}); err != nil {
		return err
	}
	if err := post(*control, map[string]any{"kind": "set_faults", "tornSnapshot": true, "responseLoss": false}); err != nil {
		return err
	}
	first, err := client.read(integratedline.SnapshotStart, integratedline.SnapshotRegisters)
	if err != nil {
		return err
	}
	second, err := client.read(integratedline.SnapshotStart, integratedline.SnapshotRegisters)
	if err != nil || same(first[4:8], second[4:8]) || first[14] != 1 || first[31]&4 != 0 {
		return fmt.Errorf("torn/overflow snapshot first=%v second=%v: %w", first, second, err)
	}
	if err := post(*control, map[string]any{"kind": "set_faults", "tornSnapshot": false, "responseLoss": true}); err != nil {
		return err
	}
	if err := client.write(command(8, 1, 13, 23, integratedline.DP2Inspection)); err == nil {
		return errors.New("response loss was reported as a successful write")
	}
	_ = client.close()
	client, err = dial(*address)
	if err != nil {
		return err
	}
	ack, err = client.read(integratedline.AckStart, integratedline.AckRegisters)
	if err != nil || integratedline.CommandStatus(ack[8]) != integratedline.StatusAccepted || ack[9] != 1 {
		return fmt.Errorf("uncertain dispatch readback=%v: %w", ack, err)
	}
	if err := client.write(command(9, 1, 14, 24, integratedline.DP2Hold)); err != nil {
		return err
	}
	snapshot, err := client.read(integratedline.SnapshotStart, integratedline.SnapshotRegisters)
	if err != nil || integratedline.Confirmation(snapshot[33]) != integratedline.CustomsHoldConfirmed {
		return fmt.Errorf("hold confirmation snapshot=%v: %w", snapshot, err)
	}
	fmt.Println("integrated-line-v2 fencing torn overflow response-loss release inspection hold PASS")
	return nil
}

type modbusClient struct {
	connection  net.Conn
	transaction uint16
}

func dial(address string) (*modbusClient, error) {
	connection, err := net.DialTimeout("tcp", address, 2*time.Second)
	if err != nil {
		return nil, err
	}
	return &modbusClient{connection: connection}, nil
}

func (client *modbusClient) close() error {
	if client.connection == nil {
		return nil
	}
	err := client.connection.Close()
	client.connection = nil
	return err
}

func (client *modbusClient) write(values []uint16) error {
	pdu := make([]byte, 6+len(values)*2)
	pdu[0] = 16
	binary.BigEndian.PutUint16(pdu[1:3], integratedline.CommandStart)
	binary.BigEndian.PutUint16(pdu[3:5], uint16(len(values)))
	pdu[5] = byte(len(values) * 2)
	for index, value := range values {
		binary.BigEndian.PutUint16(pdu[6+index*2:], value)
	}
	response, err := client.exchange(pdu)
	if err != nil {
		return err
	}
	if len(response) != 5 || response[0] != 16 {
		return fmt.Errorf("unexpected FC16 response %v", response)
	}
	return nil
}

func (client *modbusClient) read(address, quantity uint16) ([]uint16, error) {
	pdu := []byte{4, byte(address >> 8), byte(address), byte(quantity >> 8), byte(quantity)}
	response, err := client.exchange(pdu)
	if err != nil {
		return nil, err
	}
	if len(response) != 2+int(quantity)*2 || response[0] != 4 || int(response[1]) != int(quantity)*2 {
		return nil, fmt.Errorf("unexpected FC4 response %v", response)
	}
	values := make([]uint16, quantity)
	for index := range values {
		values[index] = binary.BigEndian.Uint16(response[2+index*2:])
	}
	return values, nil
}

func (client *modbusClient) exchange(pdu []byte) ([]byte, error) {
	client.transaction++
	header := make([]byte, 7)
	binary.BigEndian.PutUint16(header[0:2], client.transaction)
	binary.BigEndian.PutUint16(header[4:6], uint16(len(pdu)+1))
	header[6] = 1
	_ = client.connection.SetDeadline(time.Now().Add(2 * time.Second))
	if _, err := client.connection.Write(append(header, pdu...)); err != nil {
		return nil, err
	}
	if _, err := io.ReadFull(client.connection, header); err != nil {
		return nil, err
	}
	length := int(binary.BigEndian.Uint16(header[4:6])) - 1
	if length <= 0 || length > 254 {
		return nil, errors.New("invalid Modbus response length")
	}
	response := make([]byte, length)
	if _, err := io.ReadFull(client.connection, response); err != nil {
		return nil, err
	}
	if response[0]&0x80 != 0 {
		return nil, fmt.Errorf("Modbus exception function=%d code=%d", response[0]&0x7f, response[1])
	}
	return response, nil
}

func command(epoch, sequence, effect, payload uint64, kind integratedline.CommandKind) []uint16 {
	values := make([]uint16, integratedline.CommandRegisters)
	put64(values[0:4], epoch)
	put64(values[4:8], sequence)
	put64(values[8:12], effect)
	put64(values[12:16], payload)
	values[16] = uint16(kind)
	values[17] = 1
	return values
}

func put64(destination []uint16, value uint64) {
	for index := range 4 {
		destination[index] = uint16(value >> (48 - index*16))
	}
}

func same(left, right []uint16) bool {
	if len(left) != len(right) {
		return false
	}
	for index := range left {
		if left[index] != right[index] {
			return false
		}
	}
	return true
}

func post(base string, value any) error {
	payload, err := json.Marshal(value)
	if err != nil {
		return err
	}
	client := &http.Client{Timeout: 2 * time.Second}
	response, err := client.Post(base+"/v2/actions", "application/json", bytes.NewReader(payload))
	if err != nil {
		return err
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusOK {
		body, _ := io.ReadAll(response.Body)
		return fmt.Errorf("control status=%d body=%s", response.StatusCode, body)
	}
	return nil
}
