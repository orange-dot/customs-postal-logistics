package customspeer

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"strconv"
	"testing"
)

var testCredentials = Credentials{Reader: "reader-proof", Remote: "remote-proof", Manual: "manual-proof"}

func TestCursorGapBlocksAdvanceUntilFilled(t *testing.T) {
	handler := newHandler(t)
	appendRemote(t, handler, "request-1", statement("s-1", 1, "control_required", 1))
	appendRemote(t, handler, "request-3", statement("s-3", 3, "release_authorised", 1))
	poll := pollStatements(t, handler, 0)
	if poll.Cursor != 1 || poll.Gap == nil || poll.Gap.Expected != 2 || poll.Gap.Observed != 3 {
		t.Fatalf("gap poll=%+v", poll)
	}
	appendRemote(t, handler, "request-2", statement("s-2", 2, "control_required", 1))
	poll = pollStatements(t, handler, 1)
	if poll.Gap != nil || poll.Cursor != 3 || len(poll.Statements) != 2 {
		t.Fatalf("filled poll=%+v", poll)
	}
}

func TestResolutionIsScopedNotReleaseAndLaterRestrictionOpensEpisode(t *testing.T) {
	handler := newHandler(t)
	appendRemote(t, handler, "restriction-1", statement("s-1", 1, "manual_inspection", 1))
	resolution := ResolutionRequest{
		RequestID: "resolution-1",
		Resolution: Resolution{
			ResolutionID: "r-1", HandlingCaseID: "case-1",
			RequirementIDs: []string{"requirement-1"}, EvidenceVersions: []string{"evidence-1"},
			ActionTime: "2026-08-11T10:00:01Z",
		},
	}
	response := post(t, handler, "/v1/customs/resolutions", "manual-operator-writer", testCredentials.Manual, resolution)
	var result WriteResponse
	if response.Code != http.StatusOK || json.Unmarshal(response.Body.Bytes(), &result) != nil || result.Status != "resolution_recorded_not_release" {
		t.Fatalf("resolution status=%d body=%s", response.Code, response.Body.String())
	}
	later := statement("s-2", 2, "control_required", 2)
	appendRemote(t, handler, "restriction-2", later)
	poll := pollStatements(t, handler, 0)
	if len(poll.Statements) != 2 || poll.Statements[1].Episode != 2 {
		t.Fatalf("later episode=%+v", poll)
	}
}

func TestPrincipalsAndRequestConflictsAreDistinct(t *testing.T) {
	handler := newHandler(t)
	input := StatementRequest{RequestID: "same", Statement: statement("s-1", 1, "control_required", 1)}
	unauthorized := post(t, handler, "/v1/customs/statements", "manual-operator-writer", testCredentials.Manual, input)
	if unauthorized.Code != http.StatusUnauthorized {
		t.Fatalf("manual principal wrote remote statement: %d", unauthorized.Code)
	}
	first := post(t, handler, "/v1/customs/statements", "remote-authority-writer", testCredentials.Remote, input)
	duplicate := post(t, handler, "/v1/customs/statements", "remote-authority-writer", testCredentials.Remote, input)
	if first.Code != http.StatusOK || duplicate.Header().Get("X-Idempotent-Replay") != "true" {
		t.Fatalf("first=%d duplicate=%d", first.Code, duplicate.Code)
	}
	input.Statement.Kind = "release_authorised"
	conflict := post(t, handler, "/v1/customs/statements", "remote-authority-writer", testCredentials.Remote, input)
	if conflict.Code != http.StatusConflict {
		t.Fatalf("request conflict=%d", conflict.Code)
	}
}

func newHandler(t *testing.T) *Handler {
	t.Helper()
	handler, err := New(testCredentials)
	if err != nil {
		t.Fatal(err)
	}
	return handler
}

func statement(id string, sequence uint64, kind string, episode uint64) Statement {
	return Statement{
		StatementID: id, HandlingCaseID: "case-1", Source: "remote_authority",
		SourceSequence: sequence, Kind: kind, RequirementID: "requirement-1",
		EvidenceVersion: "evidence-1", Episode: episode, ActionTime: "2026-08-11T10:00:00Z",
	}
}

func appendRemote(t *testing.T, handler *Handler, requestID string, value Statement) {
	t.Helper()
	response := post(t, handler, "/v1/customs/statements", "remote-authority-writer", testCredentials.Remote, StatementRequest{RequestID: requestID, Statement: value})
	if response.Code != http.StatusOK {
		t.Fatalf("append status=%d body=%s", response.Code, response.Body.String())
	}
}

func pollStatements(t *testing.T, handler *Handler, cursor uint64) PollResponse {
	t.Helper()
	request := httptest.NewRequest(http.MethodGet, "/v1/customs/statements?cursor="+fmtUint(cursor), nil)
	request.Header.Set("X-Simulation-Principal", "center-runtime-reader")
	request.Header.Set("X-Simulation-Credential", testCredentials.Reader)
	response := httptest.NewRecorder()
	handler.ServeHTTP(response, request)
	var result PollResponse
	if response.Code != http.StatusOK || json.Unmarshal(response.Body.Bytes(), &result) != nil {
		t.Fatalf("poll status=%d body=%s", response.Code, response.Body.String())
	}
	return result
}

func post(t *testing.T, handler *Handler, path, principal, credential string, input any) *httptest.ResponseRecorder {
	t.Helper()
	payload, err := json.Marshal(input)
	if err != nil {
		t.Fatal(err)
	}
	request := httptest.NewRequest(http.MethodPost, path, bytes.NewReader(payload))
	request.Header.Set("X-Simulation-Principal", principal)
	request.Header.Set("X-Simulation-Credential", credential)
	response := httptest.NewRecorder()
	handler.ServeHTTP(response, request)
	return response
}

func fmtUint(value uint64) string {
	return strconv.FormatUint(value, 10)
}
