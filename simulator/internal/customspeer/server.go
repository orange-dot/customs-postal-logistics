package customspeer

import (
	"errors"
	"fmt"
	"net/http"
	"slices"
	"sort"
	"strconv"
	"sync"
	"time"

	"customs-postal-logistics/simulator/internal/peerhttp"
)

const ContractVersion = "synthetic-customs-v1"

type Credentials struct {
	Reader string
	Remote string
	Manual string
}

func (credentials Credentials) Validate() error {
	if credentials.Reader == "" || credentials.Remote == "" || credentials.Manual == "" {
		return errors.New("all simulation credentials are required")
	}
	if credentials.Reader == credentials.Remote || credentials.Reader == credentials.Manual || credentials.Remote == credentials.Manual {
		return errors.New("simulation principals require distinct credentials")
	}
	return nil
}

type Statement struct {
	StatementID     string `json:"statementId"`
	HandlingCaseID  string `json:"handlingCaseId"`
	Source          string `json:"source"`
	SourceSequence  uint64 `json:"sourceSequence"`
	Kind            string `json:"kind"`
	RequirementID   string `json:"requirementId,omitempty"`
	EvidenceVersion string `json:"evidenceVersion,omitempty"`
	Supersedes      string `json:"supersedes,omitempty"`
	Episode         uint64 `json:"episode"`
	ActionTime      string `json:"actionTime"`
}

type Resolution struct {
	ResolutionID     string   `json:"resolutionId"`
	HandlingCaseID   string   `json:"handlingCaseId"`
	RequirementIDs   []string `json:"requirementIds"`
	EvidenceVersions []string `json:"evidenceVersions"`
	ActionTime       string   `json:"actionTime"`
}

type StatementRequest struct {
	RequestID string    `json:"requestId"`
	Statement Statement `json:"statement"`
}

type ResolutionRequest struct {
	RequestID  string     `json:"requestId"`
	Resolution Resolution `json:"resolution"`
}

type WriteResponse struct {
	MessageID            string `json:"messageId"`
	ContractVersion      string `json:"contractVersion"`
	CanonicalRequestHash string `json:"canonicalRequestHash"`
	Status               string `json:"status"`
}

type PollResponse struct {
	MessageID       string      `json:"messageId"`
	ContractVersion string      `json:"contractVersion"`
	Cursor          uint64      `json:"cursor"`
	Statements      []Statement `json:"statements"`
	Gap             *Gap        `json:"gap,omitempty"`
}

type Gap struct {
	Expected uint64 `json:"expected"`
	Observed uint64 `json:"observed"`
}

type Handler struct {
	credentials Credentials
	writes      peerhttp.Ledger[WriteResponse]
	mu          sync.Mutex
	statements  []Statement
	resolutions []Resolution
}

func New(credentials Credentials) (*Handler, error) {
	if err := credentials.Validate(); err != nil {
		return nil, err
	}
	return &Handler{credentials: credentials}, nil
}

func (handler *Handler) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch {
	case request.Method == http.MethodGet && request.URL.Path == "/health/live":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "live"})
	case request.Method == http.MethodGet && request.URL.Path == "/health/ready":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "ready"})
	case request.Method == http.MethodGet && request.URL.Path == "/v1/customs/statements":
		if !handler.authorized(request, "center-runtime-reader", handler.credentials.Reader) {
			handler.unauthorized(response)
			return
		}
		handler.poll(response, request)
	case request.Method == http.MethodPost && request.URL.Path == "/v1/customs/statements":
		if !handler.authorized(request, "remote-authority-writer", handler.credentials.Remote) {
			handler.unauthorized(response)
			return
		}
		handler.appendStatement(response, request)
	case request.Method == http.MethodPost && request.URL.Path == "/v1/customs/resolutions":
		if !handler.authorized(request, "manual-operator-writer", handler.credentials.Manual) {
			handler.unauthorized(response)
			return
		}
		handler.appendResolution(response, request)
	default:
		http.NotFound(response, request)
	}
}

func (handler *Handler) poll(response http.ResponseWriter, request *http.Request) {
	cursor, err := strconv.ParseUint(request.URL.Query().Get("cursor"), 10, 64)
	if err != nil {
		peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": "cursor_required"})
		return
	}
	handler.mu.Lock()
	statements := slices.Clone(handler.statements)
	handler.mu.Unlock()
	sort.Slice(statements, func(i, j int) bool { return statements[i].SourceSequence < statements[j].SourceSequence })
	next := cursor + 1
	result := make([]Statement, 0)
	for _, statement := range statements {
		if statement.SourceSequence <= cursor {
			continue
		}
		if statement.SourceSequence != next {
			peerhttp.WriteJSON(response, http.StatusOK, PollResponse{
				MessageID:       fmt.Sprintf("customs-poll-%d-gap-%d", cursor, statement.SourceSequence),
				ContractVersion: ContractVersion, Cursor: cursor,
				Statements: result, Gap: &Gap{Expected: next, Observed: statement.SourceSequence},
			})
			return
		}
		result = append(result, statement)
		cursor = statement.SourceSequence
		next++
	}
	peerhttp.WriteJSON(response, http.StatusOK, PollResponse{
		MessageID: fmt.Sprintf("customs-poll-%d", cursor), ContractVersion: ContractVersion,
		Cursor: cursor, Statements: result,
	})
}

func (handler *Handler) appendStatement(response http.ResponseWriter, request *http.Request) {
	var input StatementRequest
	if err := peerhttp.DecodeJSON(response, request, &input); err != nil || validateStatement(input.Statement) != nil {
		peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": "invalid_statement"})
		return
	}
	result, duplicate, err := handler.writes.Remember(input.RequestID, input, func(hash string) WriteResponse {
		handler.mu.Lock()
		defer handler.mu.Unlock()
		status := "appended"
		if slices.ContainsFunc(handler.statements, func(value Statement) bool { return value.StatementID == input.Statement.StatementID }) {
			status = "statement_conflict"
		} else {
			handler.statements = append(handler.statements, input.Statement)
		}
		return WriteResponse{
			MessageID: "customs-" + input.RequestID, ContractVersion: ContractVersion,
			CanonicalRequestHash: hash, Status: status,
		}
	})
	handler.writeResult(response, result, duplicate, err)
}

func (handler *Handler) appendResolution(response http.ResponseWriter, request *http.Request) {
	var input ResolutionRequest
	if err := peerhttp.DecodeJSON(response, request, &input); err != nil || validateResolution(input.Resolution) != nil {
		peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": "invalid_resolution"})
		return
	}
	result, duplicate, err := handler.writes.Remember(input.RequestID, input, func(hash string) WriteResponse {
		handler.mu.Lock()
		defer handler.mu.Unlock()
		handler.resolutions = append(handler.resolutions, input.Resolution)
		return WriteResponse{
			MessageID: "customs-" + input.RequestID, ContractVersion: ContractVersion,
			CanonicalRequestHash: hash, Status: "resolution_recorded_not_release",
		}
	})
	handler.writeResult(response, result, duplicate, err)
}

func (handler *Handler) writeResult(response http.ResponseWriter, result WriteResponse, duplicate bool, err error) {
	if errors.Is(err, peerhttp.ErrRequestConflict) {
		peerhttp.WriteJSON(response, http.StatusConflict, map[string]string{"error": "request_conflict"})
		return
	}
	if err != nil {
		peerhttp.WriteJSON(response, http.StatusInternalServerError, map[string]string{"error": "ledger_failure"})
		return
	}
	if duplicate {
		response.Header().Set("X-Idempotent-Replay", "true")
	}
	status := http.StatusOK
	if result.Status == "statement_conflict" {
		status = http.StatusConflict
	}
	peerhttp.WriteJSON(response, status, result)
}

func (handler *Handler) authorized(request *http.Request, principal, credential string) bool {
	return request.Header.Get("X-Simulation-Principal") == principal &&
		request.Header.Get("X-Simulation-Credential") == credential
}

func (handler *Handler) unauthorized(response http.ResponseWriter) {
	peerhttp.WriteJSON(response, http.StatusUnauthorized, map[string]string{"error": "unauthenticated_principal"})
}

func validateStatement(statement Statement) error {
	if statement.StatementID == "" || statement.HandlingCaseID == "" || statement.SourceSequence == 0 || statement.Episode == 0 {
		return errors.New("statement identity, case, sequence, and episode are required")
	}
	if !slices.Contains([]string{"automatic", "remote_authority", "manual_operator"}, statement.Source) ||
		!slices.Contains([]string{"release_authorised", "control_required", "manual_inspection", "rejected"}, statement.Kind) {
		return errors.New("unsupported source or statement kind")
	}
	if _, err := time.Parse(time.RFC3339, statement.ActionTime); err != nil {
		return errors.New("actionTime must be RFC3339")
	}
	return nil
}

func validateResolution(resolution Resolution) error {
	if resolution.ResolutionID == "" || resolution.HandlingCaseID == "" || len(resolution.RequirementIDs) == 0 || len(resolution.EvidenceVersions) == 0 {
		return errors.New("resolution identity, case, requirements, and evidence versions are required")
	}
	if _, err := time.Parse(time.RFC3339, resolution.ActionTime); err != nil {
		return errors.New("actionTime must be RFC3339")
	}
	return nil
}
