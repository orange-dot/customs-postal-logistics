package registrationpeer

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
)

func TestBatchIsCoherentIdempotentAndConflictAware(t *testing.T) {
	handler, err := New("clear")
	if err != nil {
		t.Fatal(err)
	}
	input := BatchRequest{
		RequestID: "request-1", SourceRevision: 7, SnapshotTime: "2026-08-11T10:00:00Z",
		Candidates: []Candidate{{Scheme: "synthetic", Value: "Item-1"}, {Scheme: "synthetic", Value: "Alias-1"}},
	}
	first := call(t, handler, input)
	second := call(t, handler, input)
	if first.Code != http.StatusOK || second.Header().Get("X-Idempotent-Replay") != "true" || first.Body.String() != second.Body.String() {
		t.Fatalf("first=%d second=%d replay=%q", first.Code, second.Code, second.Header().Get("X-Idempotent-Replay"))
	}
	input.Candidates[0].Value = "different"
	conflict := call(t, handler, input)
	if conflict.Code != http.StatusConflict {
		t.Fatalf("conflict status=%d", conflict.Code)
	}
}

func TestAliasAndFieldModesRemainExplicit(t *testing.T) {
	for _, mode := range []string{"ambiguous", "conflicting", "corrected", "not_ready", "unidentified", "outward"} {
		handler, err := New(mode)
		if err != nil {
			t.Fatal(err)
		}
		response := call(t, handler, BatchRequest{
			RequestID: "request-" + mode, SourceRevision: 1, SnapshotTime: "2026-08-11T10:00:00Z",
			Candidates: []Candidate{{Scheme: "synthetic", Value: "one"}, {Scheme: "synthetic", Value: "two"}},
		})
		if response.Code != http.StatusOK {
			t.Fatalf("mode=%s status=%d", mode, response.Code)
		}
		var result BatchResponse
		if err := json.Unmarshal(response.Body.Bytes(), &result); err != nil || result.ApplicationDecision == "" || len(result.FieldStatuses) == 0 {
			t.Fatalf("mode=%s result=%+v err=%v", mode, result, err)
		}
	}
}

func call(t *testing.T, handler http.Handler, input BatchRequest) *httptest.ResponseRecorder {
	t.Helper()
	payload, err := json.Marshal(input)
	if err != nil {
		t.Fatal(err)
	}
	request := httptest.NewRequest(http.MethodPost, "/v1/registration/batch-lookup", bytes.NewReader(payload))
	response := httptest.NewRecorder()
	handler.ServeHTTP(response, request)
	return response
}
