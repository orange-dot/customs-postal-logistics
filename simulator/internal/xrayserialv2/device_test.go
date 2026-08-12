package xrayserialv2

import (
	"bytes"
	"net"
	"testing"
)

func TestOperationLedgerDuplicateConflictAndRestart(t *testing.T) {
	device := NewDevice()
	request := operationRequest("op-1", "hash-1", 7, Acquisition)
	first, _ := device.Apply(request)
	duplicate, _ := device.Apply(request)
	if first.Status != Completed || duplicate.Status != Completed {
		t.Fatalf("first=%s duplicate=%s", first.Status, duplicate.Status)
	}
	conflicting := request
	conflicting.PayloadHash = "hash-2"
	conflict, _ := device.Apply(conflicting)
	if conflict.Status != OperationConflict {
		t.Fatalf("conflict=%s", conflict.Status)
	}
	oldEpoch := device.Epoch()
	device.Restart()
	unknown, _ := device.Apply(Message{
		FrameKind: StatusRequest, OperationID: request.OperationID,
		DeviceEpoch: oldEpoch, OperationKind: GetStatus,
	})
	if unknown.Status != OperationUnknownAfterRestart {
		t.Fatalf("restart status=%s", unknown.Status)
	}
}

func TestResponseLossIsRecoveredByStatus(t *testing.T) {
	device := NewDevice()
	server, err := Listen("127.0.0.1:0", device)
	if err != nil {
		t.Fatal(err)
	}
	defer server.Close()
	device.DropNextResponse()
	connection, err := net.Dial("tcp", server.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	request := operationRequest("op-response-loss", "hash", 9, Clear)
	if err := Write(connection, request); err != nil {
		t.Fatal(err)
	}
	if _, err := Read(connection); err == nil {
		t.Fatal("response-loss connection returned a response")
	}
	_ = connection.Close()

	connection, err = net.Dial("tcp", server.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer connection.Close()
	if err := Write(connection, Message{
		FrameKind: StatusRequest, OperationID: request.OperationID,
		DeviceEpoch: device.Epoch(), OperationKind: GetStatus,
	}); err != nil {
		t.Fatal(err)
	}
	status, err := Read(connection)
	if err != nil || status.Status != Completed {
		t.Fatalf("status=%s err=%v", status.Status, err)
	}
}

func TestFrameRoundTripsAndRejectsCorruption(t *testing.T) {
	message := operationRequest("op-frame", "hash-frame", 2, Handoff)
	frame, err := Encode(message)
	if err != nil {
		t.Fatal(err)
	}
	decoded, err := Read(bytes.NewReader(frame))
	if err != nil || decoded.OperationID != message.OperationID {
		t.Fatalf("decoded=%+v err=%v", decoded, err)
	}
	frame[len(frame)-1] ^= 0xff
	if _, err := Read(bytes.NewReader(frame)); err == nil {
		t.Fatal("corrupt frame was accepted")
	}
}

func operationRequest(id, hash string, owner uint64, kind OperationKind) Message {
	return Message{
		FrameKind: OperationRequest, OperationID: id, PayloadHash: hash,
		LineOwnerEpoch: owner, OperationKind: kind,
	}
}
