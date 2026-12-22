package main

import (
	"encoding/json"
	"fmt"
)

type statement struct {
	StatementID        string  `json:"statementId"`
	StatementKind      string  `json:"statementKind"`
	SourceAuthority    string  `json:"sourceAuthority"`
	HandlingCaseID     string  `json:"handlingCaseId"`
	TransitID          string  `json:"transitId"`
	CancelsStatementID *string `json:"cancelsStatementId"`
}

type transition struct {
	StatementID string `json:"statementId"`
	From        string `json:"from"`
	To          string `json:"to"`
}

// ledger is the probe's reference reading of the statement stream. It is an
// oracle for this gate, not a product decision composer. A gap never delays a
// requirement, and never lets a later cancellation take effect early.
type ledger struct {
	statements        map[string]statement
	hashes            map[string]string
	bySequence        map[uint64]string
	requirements      map[string]string
	applied           uint64
	highestSeen       uint64
	duplicates        int
	identityConflicts int
}

func newLedger() *ledger {
	return &ledger{
		statements: make(map[string]statement), hashes: make(map[string]string),
		bySequence: make(map[uint64]string), requirements: make(map[string]string),
	}
}

func (ledger *ledger) observe(contract contract, received envelope) (statement, []transition, error) {
	var body statement
	if err := json.Unmarshal(received.Body, &body); err != nil {
		return body, nil, err
	}
	if body.StatementID != received.MessageID || body.SourceAuthority != contract.SourceAuthority {
		return body, nil, fmt.Errorf("statement %q is not attributed to the configured authority", received.MessageID)
	}
	if known, found := ledger.hashes[received.MessageID]; found {
		if known == received.PayloadHash {
			ledger.duplicates++
		} else {
			ledger.identityConflicts++
		}
		return body, nil, nil
	}
	if other, found := ledger.bySequence[received.SourceSequence]; found {
		return body, nil, fmt.Errorf("sequence %d carries %q and %q", received.SourceSequence, other, received.MessageID)
	}
	ledger.hashes[received.MessageID] = received.PayloadHash
	ledger.statements[received.MessageID] = body
	ledger.bySequence[received.SourceSequence] = received.MessageID
	ledger.highestSeen = max(ledger.highestSeen, received.SourceSequence)

	var changes []transition
	switch body.StatementKind {
	case "InterceptBeforeDp2", "RetrieveAfterDp2":
		ledger.requirements[body.StatementID] = "Active"
		changes = append(changes, transition{StatementID: body.StatementID, From: "", To: "Active"})
	case "Cancellation":
	default:
		return body, nil, fmt.Errorf("statement kind %q is outside the contract", body.StatementKind)
	}
	for {
		id, found := ledger.bySequence[ledger.applied+1]
		if !found {
			return body, changes, nil
		}
		ledger.applied++
		next := ledger.statements[id]
		if next.StatementKind != "Cancellation" {
			continue
		}
		if next.CancelsStatementID == nil || ledger.requirements[*next.CancelsStatementID] != "Active" {
			return body, changes, fmt.Errorf("cancellation %q references no active requirement", id)
		}
		target := ledger.statements[*next.CancelsStatementID]
		if target.HandlingCaseID != next.HandlingCaseID || target.TransitID != next.TransitID {
			return body, changes, fmt.Errorf("cancellation %q names another subject", id)
		}
		ledger.requirements[*next.CancelsStatementID] = "Cancelled"
		changes = append(changes, transition{StatementID: *next.CancelsStatementID, From: "Active", To: "Cancelled"})
	}
}
