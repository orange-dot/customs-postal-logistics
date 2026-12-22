// Package independentpeer simulates one independent control authority behind
// separate control and data channels. It issues attributed statements and
// records what the consumer reports. It never decides a route, a release, or a
// physical outcome.
package independentpeer

import (
	"errors"
	"time"

	"customs-postal-logistics/simulator/internal/independentprotocol"
)

const historyCapacity = 256

const (
	stateActive    = "Active"
	stateCancelled = "Cancelled"
)

// Refusals of a simulation action. The text is the public refusal code.
var (
	ErrInvalidStatement     = errors.New("invalid_statement")
	ErrForeignAuthority     = errors.New("foreign_authority")
	ErrIdentityConflict     = errors.New("statement_identity_conflict")
	ErrUnknownRequirement   = errors.New("unknown_requirement")
	ErrSubjectMismatch      = errors.New("cancellation_subject_mismatch")
	ErrAlreadyCancelled     = errors.New("already_cancelled")
	ErrHistoryCapacity      = errors.New("history_capacity_exhausted")
	ErrUnknownStatement     = errors.New("unknown_statement")
	ErrUnknownFault         = errors.New("unknown_fault")
	ErrUnknownChannel       = errors.New("unknown_channel")
	ErrUnknownDeliveryOrder = errors.New("unknown_delivery_order")
)

// StatementRequest is the synthetic operator input for one statement.
type StatementRequest struct {
	StatementID        string `json:"statementId"`
	StatementKind      string `json:"statementKind"`
	SourceAuthority    string `json:"sourceAuthority"`
	HandlingCaseID     string `json:"handlingCaseId"`
	TransitID          string `json:"transitId"`
	EvidenceVersion    uint64 `json:"evidenceVersion"`
	CancelsStatementID string `json:"cancelsStatementId,omitempty"`
}

type RequirementView struct {
	StatementID   string `json:"statementId"`
	StatementKind string `json:"statementKind"`
	State         string `json:"state"`
	CancelledBy   string `json:"cancelledBy"`
	Receipts      int    `json:"receipts"`
}

type issuedStatement struct {
	request  StatementRequest
	sequence uint64
	frame    []byte
}

type requirement struct {
	kind        string
	subject     [2]string
	cancelledBy string
	receipts    int
}

// authority is append-only statement history plus the requirement state
// derived from it. issue is the only operation that can cancel a requirement.
type authority struct {
	name         string
	epoch        uint64
	history      []issuedStatement
	byID         map[string]int
	requirements map[string]*requirement
}

func newAuthority(name string, epoch uint64) *authority {
	return &authority{name: name, epoch: epoch, byID: make(map[string]int), requirements: make(map[string]*requirement)}
}

func (authority *authority) sequence() uint64 { return uint64(len(authority.history)) }

// issue appends one statement. Reissuing identical input returns nil without
// a second history entry; the same identity with other content is refused.
func (authority *authority) issue(request StatementRequest, now time.Time) (*issuedStatement, error) {
	if index, found := authority.byID[request.StatementID]; found {
		if authority.history[index].request != request {
			return nil, ErrIdentityConflict
		}
		return nil, nil
	}
	if request.SourceAuthority != authority.name {
		return nil, ErrForeignAuthority
	}
	if request.StatementID == "" || request.HandlingCaseID == "" || request.TransitID == "" || request.EvidenceVersion == 0 {
		return nil, ErrInvalidStatement
	}
	if len(authority.history) >= historyCapacity {
		return nil, ErrHistoryCapacity
	}

	subject := [2]string{request.HandlingCaseID, request.TransitID}
	var cancelled *requirement
	var cancels *string
	switch request.StatementKind {
	case independentprotocol.StatementIntercept, independentprotocol.StatementRetrieve:
		if request.CancelsStatementID != "" {
			return nil, ErrInvalidStatement
		}
	case independentprotocol.StatementCancellation:
		target, found := authority.requirements[request.CancelsStatementID]
		switch {
		case !found:
			return nil, ErrUnknownRequirement
		case target.subject != subject:
			return nil, ErrSubjectMismatch
		case target.cancelledBy != "":
			return nil, ErrAlreadyCancelled
		}
		cancelled = target
		cancels = &request.CancelsStatementID
	default:
		return nil, ErrInvalidStatement
	}

	at := now.UTC().Format(independentprotocol.SourceTimeLayout)
	sequence := authority.sequence() + 1
	envelope, err := independentprotocol.NewEnvelope(
		independentprotocol.ChannelControl, independentprotocol.KindControlStatement, request.StatementID,
		nil, authority.epoch, sequence, now,
		independentprotocol.Statement{
			StatementID: request.StatementID, StatementKind: request.StatementKind, SourceAuthority: request.SourceAuthority,
			HandlingCaseID: request.HandlingCaseID, TransitID: request.TransitID, EvidenceVersion: request.EvidenceVersion,
			ActionTime: at, ValidFrom: at, CancelsStatementID: cancels,
		})
	if err != nil {
		return nil, err
	}
	frame, err := independentprotocol.EncodeFrame(envelope)
	if err != nil {
		return nil, err
	}
	issued := issuedStatement{request: request, sequence: sequence, frame: frame}
	authority.byID[request.StatementID] = len(authority.history)
	authority.history = append(authority.history, issued)
	if cancelled != nil {
		cancelled.cancelledBy = request.StatementID
	} else {
		authority.requirements[request.StatementID] = &requirement{kind: request.StatementKind, subject: subject}
	}
	return &issued, nil
}

// receive records that the consumer reports having a statement. It is a
// transport fact and deliberately has no path to requirement state.
func (authority *authority) receive(statementID string) error {
	if _, found := authority.byID[statementID]; !found {
		return ErrUnknownStatement
	}
	if target, found := authority.requirements[statementID]; found {
		target.receipts++
	}
	return nil
}

func (authority *authority) after(sequence uint64) []issuedStatement {
	return authority.history[sequence:]
}

func (authority *authority) statement(statementID string) (issuedStatement, error) {
	index, found := authority.byID[statementID]
	if !found {
		return issuedStatement{}, ErrUnknownStatement
	}
	return authority.history[index], nil
}

func (authority *authority) views() []RequirementView {
	views := make([]RequirementView, 0, len(authority.requirements))
	for _, issued := range authority.history {
		target, found := authority.requirements[issued.request.StatementID]
		if !found {
			continue
		}
		state := stateActive
		if target.cancelledBy != "" {
			state = stateCancelled
		}
		views = append(views, RequirementView{
			StatementID: issued.request.StatementID, StatementKind: target.kind, State: state,
			CancelledBy: target.cancelledBy, Receipts: target.receipts,
		})
	}
	return views
}
