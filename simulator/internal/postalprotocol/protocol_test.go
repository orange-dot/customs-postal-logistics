package postalprotocol

import (
	"bytes"
	"encoding/binary"
	"strings"
	"testing"
)

func TestFragmentationAndCoalescing(t *testing.T) {
	body := RouteCommand{
		PostalSortCaseID: "aaaaaaaa-0000-0000-0000-000000000001",
		RouteIntentID:    "bbbbbbbb-0000-0000-0000-000000000001",
		CaseRevision:     4, PhysicalPort: 7,
	}
	operationID := "operation-1"
	envelope, err := NewEnvelope("PreparePostalRoute", "request-1", nil, &operationID, 4, 1, 0, body)
	if err != nil {
		t.Fatal(err)
	}
	var encoded bytes.Buffer
	if err := WriteFrame(&encoded, envelope); err != nil {
		t.Fatal(err)
	}
	fragmented := &oneByteReader{source: bytes.NewReader(encoded.Bytes())}
	decoded, err := ReadFrame(fragmented)
	if err != nil || decoded.RequestMessageID != "request-1" {
		t.Fatalf("fragmented frame: envelope=%+v err=%v", decoded, err)
	}
	coalesced := bytes.NewReader(append(encoded.Bytes(), encoded.Bytes()...))
	for range 2 {
		if _, err := ReadFrame(coalesced); err != nil {
			t.Fatal(err)
		}
	}
}

func TestFailClosedFrames(t *testing.T) {
	tests := []struct {
		name string
		data []byte
	}{
		{name: "zero", data: []byte{0, 0, 0, 0}},
		{name: "oversize", data: []byte{0, 1, 0, 1}},
		{name: "invalid utf8", data: frame([]byte{0xff})},
		{name: "duplicate", data: frame([]byte(`{"contractVersion":"postal-tcp-v1","contractVersion":"postal-tcp-v1"}`))},
		{name: "trailing", data: frame([]byte(`{} {}`))},
	}
	for _, test := range tests {
		t.Run(test.name, func(t *testing.T) {
			if _, err := ReadFrame(bytes.NewReader(test.data)); err == nil {
				t.Fatal("malformed frame accepted")
			}
		})
	}
}

func TestUnknownBodyPropertyRejected(t *testing.T) {
	payload := []byte(`{"postalSortCaseId":"a","routeIntentId":"b","caseRevision":1,"physicalPort":7,"exceptionRoute":false,"extra":true}`)
	hash, err := HashPayload(payload)
	if err != nil {
		t.Fatal(err)
	}
	envelope := Envelope{
		ContractVersion: ContractVersion, MessageKind: "PreparePostalRoute", RequestMessageID: "request",
		OwnerEpoch: 1, SourceTime: "2026-08-12T00:00:00Z", CanonicalPayloadHash: hash, Body: payload,
	}
	if _, err := DecodeBody[RouteCommand](envelope); err == nil || !strings.Contains(err.Error(), "unknown field") {
		t.Fatalf("unknown body property not rejected: %v", err)
	}
}

type oneByteReader struct{ source *bytes.Reader }

func (reader *oneByteReader) Read(destination []byte) (int, error) {
	if len(destination) > 1 {
		destination = destination[:1]
	}
	return reader.source.Read(destination)
}

func frame(body []byte) []byte {
	result := make([]byte, 4+len(body))
	binary.BigEndian.PutUint32(result[:4], uint32(len(body)))
	copy(result[4:], body)
	return result
}
