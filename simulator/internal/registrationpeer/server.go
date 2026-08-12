package registrationpeer

import (
	"errors"
	"fmt"
	"net/http"
	"strings"
	"sync"
	"time"

	"customs-postal-logistics/simulator/internal/peerhttp"
)

const ContractVersion = "synthetic-registration-v1"

type Candidate struct {
	Scheme string `json:"scheme"`
	Value  string `json:"value"`
}

type BatchRequest struct {
	RequestID      string      `json:"requestId"`
	SourceRevision uint64      `json:"sourceRevision"`
	SnapshotTime   string      `json:"snapshotTime"`
	Candidates     []Candidate `json:"candidates"`
}

type AliasGroup struct {
	HandlingCaseID string      `json:"handlingCaseId"`
	Aliases        []Candidate `json:"aliases"`
}

type FieldStatus struct {
	Field  string `json:"field"`
	Status string `json:"status"`
}

type BatchResponse struct {
	MessageID            string        `json:"messageId"`
	ContractVersion      string        `json:"contractVersion"`
	CanonicalRequestHash string        `json:"canonicalRequestHash"`
	SourceRevision       uint64        `json:"sourceRevision"`
	SnapshotTime         string        `json:"snapshotTime"`
	AliasGroups          []AliasGroup  `json:"aliasGroups"`
	FieldStatuses        []FieldStatus `json:"fieldStatuses"`
	Freshness            string        `json:"freshness"`
	ApplicationDecision  string        `json:"applicationDecision"`
}

type Handler struct {
	mode   string
	ledger peerhttp.Ledger[BatchResponse]
	lossMu sync.Mutex
	lost   map[string]struct{}
}

func New(mode string) (*Handler, error) {
	switch mode {
	case "clear", "outward", "not_ready", "unidentified", "ambiguous", "conflicting", "corrected":
		return &Handler{mode: mode, lost: make(map[string]struct{})}, nil
	default:
		return nil, fmt.Errorf("unsupported registration mode %q", mode)
	}
}

func (handler *Handler) ServeHTTP(response http.ResponseWriter, request *http.Request) {
	switch {
	case request.Method == http.MethodGet && request.URL.Path == "/health/live":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "live"})
	case request.Method == http.MethodGet && request.URL.Path == "/health/ready":
		peerhttp.WriteJSON(response, http.StatusOK, map[string]string{"status": "ready"})
	case request.Method == http.MethodPost && request.URL.Path == "/v1/registration/batch-lookup":
		handler.batch(response, request)
	default:
		http.NotFound(response, request)
	}
}

func (handler *Handler) batch(response http.ResponseWriter, request *http.Request) {
	var input BatchRequest
	if err := peerhttp.DecodeJSON(response, request, &input); err != nil {
		peerhttp.WriteJSON(response, http.StatusBadRequest, map[string]string{"error": err.Error()})
		return
	}
	if err := validate(input); err != nil {
		peerhttp.WriteJSON(response, http.StatusUnprocessableEntity, map[string]string{"error": err.Error()})
		return
	}
	result, duplicate, err := handler.ledger.Remember(input.RequestID, input, func(hash string) BatchResponse {
		return handler.build(input, hash)
	})
	if errors.Is(err, peerhttp.ErrRequestConflict) {
		peerhttp.WriteJSON(response, http.StatusConflict, map[string]string{"error": "request_conflict"})
		return
	}
	if err != nil {
		peerhttp.WriteJSON(response, http.StatusInternalServerError, map[string]string{"error": "ledger_failure"})
		return
	}
	if request.Header.Get("X-Simulate-Response-Loss") == "once" && handler.firstLoss(input.RequestID) && peerhttp.DropResponse(response) {
		return
	}
	if duplicate {
		response.Header().Set("X-Idempotent-Replay", "true")
	}
	peerhttp.WriteJSON(response, http.StatusOK, result)
}

func (handler *Handler) build(input BatchRequest, hash string) BatchResponse {
	aliases := make([]Candidate, len(input.Candidates))
	copy(aliases, input.Candidates)
	groups := []AliasGroup{}
	decision := handler.mode
	statuses := []FieldStatus{{Field: "identity", Status: "present"}, {Field: "readiness", Status: "present"}}
	switch handler.mode {
	case "clear", "outward", "corrected":
		groups = append(groups, AliasGroup{HandlingCaseID: "50000000-0000-0000-0000-000000000001", Aliases: aliases})
	case "ambiguous":
		groups = append(groups,
			AliasGroup{HandlingCaseID: "50000000-0000-0000-0000-000000000001", Aliases: aliases[:1]},
			AliasGroup{HandlingCaseID: "50000000-0000-0000-0000-000000000002", Aliases: aliases[len(aliases)-1:]})
	case "conflicting":
		decision = "not_ready"
		statuses[0].Status = "conflicting"
	case "not_ready":
		statuses[1].Status = "absent"
	case "unidentified":
		statuses[0].Status = "absent"
	}
	if handler.mode == "corrected" {
		statuses[0].Status = "corrected"
		decision = "clear"
	}
	return BatchResponse{
		MessageID: "registration-" + input.RequestID, ContractVersion: ContractVersion,
		CanonicalRequestHash: hash, SourceRevision: input.SourceRevision,
		SnapshotTime: input.SnapshotTime, AliasGroups: groups, FieldStatuses: statuses,
		Freshness: "fresh", ApplicationDecision: decision,
	}
}

func (handler *Handler) firstLoss(requestID string) bool {
	handler.lossMu.Lock()
	defer handler.lossMu.Unlock()
	if _, exists := handler.lost[requestID]; exists {
		return false
	}
	handler.lost[requestID] = struct{}{}
	return true
}

func validate(input BatchRequest) error {
	if input.RequestID == "" || input.SourceRevision == 0 || len(input.Candidates) == 0 || len(input.Candidates) > 4 {
		return errors.New("bounded request identity, revision, and candidates are required")
	}
	if _, err := time.Parse(time.RFC3339, input.SnapshotTime); err != nil {
		return errors.New("snapshotTime must be RFC3339")
	}
	for _, candidate := range input.Candidates {
		if strings.TrimSpace(candidate.Scheme) == "" || strings.TrimSpace(candidate.Value) == "" {
			return errors.New("candidate scheme and value are required")
		}
	}
	return nil
}
