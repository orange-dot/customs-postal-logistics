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

	"customs-postal-logistics/simulator/internal/integratedlinev3"
)

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, "line-v3-probe:", err)
		os.Exit(1)
	}
}

func run() error {
	address := flag.String("address", "127.0.0.1:1503", "integrated v3 Modbus address")
	control := flag.String("control", "http://127.0.0.1:18083", "plant v3 control base address")
	output := flag.String("output", "", "optional JSON result path")
	flag.Parse()
	results := make([]map[string]any, 0, 12)
	client, err := dial(*address)
	if err != nil {
		return err
	}
	defer client.close()
	if err := post(*control, map[string]any{"kind": "set_postal_occupancy", "occupancyCount": 1}); err != nil {
		return err
	}
	if err := client.write(command(7, 1, 11, 21, integratedlinev3.PostalPlannedRoute, 7)); err != nil {
		return err
	}
	ack, err := client.read(integratedlinev3.AckStart, integratedlinev3.AckRegisters)
	if err != nil || integratedlinev3.CommandStatus(ack[17]) != integratedlinev3.StatusAccepted || ack[16] != 7 {
		return fmt.Errorf("planned route ack=%v: %w", ack, err)
	}
	snapshot, err := client.read(integratedlinev3.SnapshotStart, integratedlinev3.SnapshotRegisters)
	if err != nil || snapshot[42] != 1 || snapshot[43] != 7 || snapshot[44]&1 == 0 {
		return fmt.Errorf("planned route snapshot=%v: %w", snapshot, err)
	}
	results = append(results, result("planned-route-readback", "pass"))

	if err := client.write(command(6, 2, 12, 22, integratedlinev3.PostalExceptionRoute, 63)); err != nil {
		return err
	}
	ack, err = client.read(integratedlinev3.AckStart, integratedlinev3.AckRegisters)
	if err != nil || integratedlinev3.CommandStatus(ack[17]) != integratedlinev3.StatusStaleEpoch {
		return fmt.Errorf("stale epoch ack=%v: %w", ack, err)
	}
	results = append(results, result("stale-owner", "pass"))

	if err := post(*control, map[string]any{
		"kind": "set_faults", "faults": integratedlinev3.Faults{ResponseLoss: true},
	}); err != nil {
		return err
	}
	if err := client.write(command(8, 1, 13, 23, integratedlinev3.PostalExceptionRoute, 63)); err == nil {
		return errors.New("response loss reported a successful write")
	}
	_ = client.close()
	client, err = dial(*address)
	if err != nil {
		return err
	}
	ack, err = client.read(integratedlinev3.AckStart, integratedlinev3.AckRegisters)
	if err != nil || integratedlinev3.CommandStatus(ack[17]) != integratedlinev3.StatusAccepted || ack[18] != 1 || ack[16] != 63 {
		return fmt.Errorf("uncertain write status recovery ack=%v: %w", ack, err)
	}
	results = append(results, result("response-loss-readback", "pass"))

	faults := []struct {
		name  string
		value integratedlinev3.Faults
		bit   uint16
	}{
		{name: "wrong-route", value: integratedlinev3.Faults{WrongRoute: true}, bit: 4},
		{name: "full-chute", value: integratedlinev3.Faults{FullChute: true}, bit: 8},
		{name: "occupancy-mismatch", value: integratedlinev3.Faults{OccupancyMismatch: true}, bit: 16},
		{name: "plant-fault", value: integratedlinev3.Faults{PlantFault: true}, bit: 32},
	}
	sequence := uint64(2)
	for _, fault := range faults {
		if err := post(*control, map[string]any{"kind": "set_faults", "faults": fault.value}); err != nil {
			return err
		}
		if err := client.write(command(8, sequence, 20+sequence, 30+sequence, integratedlinev3.PostalExceptionRoute, 63)); err != nil {
			return err
		}
		snapshot, err = client.read(integratedlinev3.SnapshotStart, integratedlinev3.SnapshotRegisters)
		ack, ackErr := client.read(integratedlinev3.AckStart, integratedlinev3.AckRegisters)
		if err != nil || ackErr != nil {
			return errors.Join(err, ackErr)
		}
		if fault.name == "full-chute" && integratedlinev3.CommandStatus(ack[17]) != integratedlinev3.StatusRejected {
			return fmt.Errorf("full chute ack=%v", ack)
		}
		if fault.name == "plant-fault" && integratedlinev3.CommandStatus(ack[17]) != integratedlinev3.StatusFault {
			return fmt.Errorf("plant fault ack=%v", ack)
		}
		if snapshot[44]&fault.bit == 0 {
			return fmt.Errorf("fault %s missing from snapshot %v", fault.name, snapshot)
		}
		results = append(results, result(fault.name, "pass"))
		sequence++
	}

	if err := post(*control, map[string]any{"kind": "restart"}); err != nil {
		return err
	}
	if err := client.write(command(7, sequence, 40, 50, integratedlinev3.PostalPlannedRoute, 7)); err != nil {
		return err
	}
	ack, err = client.read(integratedlinev3.AckStart, integratedlinev3.AckRegisters)
	if err != nil || integratedlinev3.CommandStatus(ack[17]) != integratedlinev3.StatusStaleEpoch {
		return fmt.Errorf("restart stale owner ack=%v: %w", ack, err)
	}
	results = append(results, result("restart-stale-owner", "pass"))

	if *output != "" {
		content, marshalErr := json.MarshalIndent(results, "", "  ")
		if marshalErr != nil {
			return marshalErr
		}
		if err := os.WriteFile(*output, append(content, '\n'), 0o644); err != nil {
			return err
		}
	}
	fmt.Println("integrated-postal-line-v3 planned exception stale response-loss wrong-route full-chute occupancy-mismatch fault PASS")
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
	binary.BigEndian.PutUint16(pdu[1:3], integratedlinev3.CommandStart)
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
	if client.connection == nil {
		return nil, errors.New("Modbus connection is closed")
	}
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

func command(epoch, sequence, effect, payload uint64, kind integratedlinev3.CommandKind, port uint16) []uint16 {
	values := make([]uint16, integratedlinev3.CommandRegisters)
	put64(values[0:4], epoch)
	put64(values[4:8], sequence)
	put64(values[8:12], effect)
	put64(values[12:16], payload)
	values[16] = uint16(kind)
	values[17] = port
	if kind == integratedlinev3.PostalExceptionRoute {
		values[18] = 1
	}
	values[19] = 1
	return values
}

func put64(destination []uint16, value uint64) {
	for index := range 4 {
		destination[index] = uint16(value >> (48 - index*16))
	}
}

func post(base string, value any) error {
	payload, err := json.Marshal(value)
	if err != nil {
		return err
	}
	client := &http.Client{Timeout: 2 * time.Second}
	response, err := client.Post(base+"/v3/actions", "application/json", bytes.NewReader(payload))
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

func result(name, status string) map[string]any {
	return map[string]any{"check": name, "status": status}
}
