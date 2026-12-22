package independentprotocol

import (
	"bytes"
	"encoding/binary"
	"errors"
	"io"
	"strings"
	"testing"
	"testing/iotest"
	"time"
)

var testTime = time.Date(2026, 1, 2, 3, 4, 5, 0, time.UTC)

func TestFramesSurviveFragmentationAndCoalescing(t *testing.T) {
	stream := append(frame(t, "receipt-1"), frame(t, "receipt-2")...)
	for name, reader := range map[string]io.Reader{
		"coalesced":   bytes.NewReader(stream),
		"single-byte": iotest.OneByteReader(bytes.NewReader(stream)),
	} {
		t.Run(name, func(t *testing.T) {
			for _, expected := range []string{"receipt-1", "receipt-2"} {
				envelope, err := ReadFrame(reader)
				if err != nil {
					t.Fatal(err)
				}
				if envelope.MessageID != expected {
					t.Fatalf("message=%s, want %s", envelope.MessageID, expected)
				}
			}
			if _, err := ReadFrame(reader); !errors.Is(err, io.EOF) {
				t.Fatalf("clean end of stream reported %v", err)
			}
		})
	}
}

func TestInvalidFramesHaveClosedFailureCodes(t *testing.T) {
	valid := string(frame(t, "receipt-1")[4:])
	replace := func(before, after string) []byte {
		t.Helper()
		if !strings.Contains(valid, before) {
			t.Fatalf("fixture lacks %q", before)
		}
		return prefixed(strings.Replace(valid, before, after, 1))
	}
	cases := map[string]struct {
		content []byte
		code    string
	}{
		"empty frame":        {prefixed(""), "zero_length_frame"},
		"oversize":           {binary.BigEndian.AppendUint32(nil, MaximumBodyBytes+1), "oversize_frame"},
		"short prefix":       {[]byte{0, 0}, "truncated_frame"},
		"short body":         {prefixed(valid)[:20], "truncated_frame"},
		"not utf-8":          {prefixed("{\"\xff\":1}"), "invalid_utf8"},
		"not json":           {prefixed("{"), "malformed_json"},
		"not an object":      {prefixed("[]"), "malformed_json"},
		"trailing json":      {prefixed(valid + "{}"), "malformed_json"},
		"duplicate property": {replace(`{"contractVersion"`, `{"channel":"control","contractVersion"`), "duplicate_property"},
		"case variant":       {replace(`"messageKind"`, `"MessageKind"`), "missing_field"},
		"extra property":     {replace(`{"contractVersion"`, `{"released":true,"contractVersion"`), "unknown_field"},
		"null identity":      {replace(`"messageId":"receipt-1"`, `"messageId":null`), "invalid_field"},
		"version":            {replace(ContractVersion, "independent-control-tcp-v2"), "unsupported_version"},
		"unknown kind":       {replace(`"StatementReceipt"`, `"ReleaseAuthorised"`), "unknown_kind"},
		"changed body":       {replace("statement-1", "statement-2"), "payload_hash_mismatch"},
		"local source time":  {replace("2026-01-02T03:04:05.0000000Z", "2026-01-02T03:04:05+01:00"), "invalid_field"},
	}
	for name, test := range cases {
		t.Run(name, func(t *testing.T) {
			_, err := ReadFrame(bytes.NewReader(test.content))
			var failure *Error
			if !errors.As(err, &failure) {
				t.Fatalf("error=%v is not a protocol error", err)
			}
			if failure.Code != test.code {
				t.Fatalf("code=%s, want %s", failure.Code, test.code)
			}
		})
	}
}

func TestBodyDecodingRequiresEveryDeclaredField(t *testing.T) {
	envelope, err := NewEnvelope(ChannelData, KindItemSnapshot, "snapshot-1", nil, 0, 0, testTime,
		map[string]any{"transferId": "transfer-1"})
	if err != nil {
		t.Fatal(err)
	}
	_, err = DecodeBody[ItemSnapshot](envelope)
	var failure *Error
	if !errors.As(err, &failure) || failure.Code != "missing_field" {
		t.Fatalf("partial snapshot was accepted: %v", err)
	}
}

func TestProofIsBoundToRoleChannelAndNonces(t *testing.T) {
	key := []byte("unit-test-key")
	reference := Proof(key, "consumer", ChannelControl, "principal", "nonce-a", "nonce-b")
	for name, other := range map[string]string{
		"role":    Proof(key, "peer", ChannelControl, "principal", "nonce-a", "nonce-b"),
		"channel": Proof(key, "consumer", ChannelData, "principal", "nonce-a", "nonce-b"),
		"nonce":   Proof(key, "consumer", ChannelControl, "principal", "nonce-a", "nonce-c"),
		"key":     Proof([]byte("other"), "consumer", ChannelControl, "principal", "nonce-a", "nonce-b"),
	} {
		if other == reference {
			t.Fatalf("proof ignores %s", name)
		}
	}
}

func frame(t *testing.T, messageID string) []byte {
	t.Helper()
	envelope, err := NewEnvelope(ChannelControl, KindStatementReceipt, messageID, nil, 0, 0, testTime,
		StatementReceipt{StatementID: "statement-1"})
	if err != nil {
		t.Fatal(err)
	}
	content, err := EncodeFrame(envelope)
	if err != nil {
		t.Fatal(err)
	}
	return content
}

func prefixed(body string) []byte {
	return append(binary.BigEndian.AppendUint32(nil, uint32(len(body))), body...)
}
