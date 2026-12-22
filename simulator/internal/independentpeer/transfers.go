package independentpeer

import "customs-postal-logistics/simulator/internal/independentprotocol"

const requestLedgerCapacity = 4096

type TransferView struct {
	TransferID    string `json:"transferId"`
	State         string `json:"state"`
	DeclaredItems uint64 `json:"declaredItems"`
	ReceivedItems uint64 `json:"receivedItems"`
}

type transfer struct {
	view    TransferView
	session *session
}

// transfers tracks data-channel item transfers. It holds no reference to the
// authority: a transfer cannot influence a requirement.
type transfers struct {
	order      []*transfer
	rejectNext bool
}

func (transfers *transfers) find(id string) *transfer {
	for _, candidate := range transfers.order {
		if candidate.view.TransferID == id {
			return candidate
		}
	}
	return nil
}

func (transfers *transfers) start(owner *session, body independentprotocol.TransferStart) (string, string) {
	if body.TransferID == "" || body.DeclaredItems == 0 {
		return independentprotocol.ResultRejected, "invalid_transfer"
	}
	if transfers.find(body.TransferID) != nil {
		return independentprotocol.ResultRejected, "transfer_identity_reused"
	}
	for _, existing := range transfers.order {
		if existing.view.State == "Open" {
			return independentprotocol.ResultRejected, "transfer_already_open"
		}
	}
	created := &transfer{session: owner, view: TransferView{TransferID: body.TransferID, State: "Open", DeclaredItems: body.DeclaredItems}}
	transfers.order = append(transfers.order, created)
	if transfers.rejectNext {
		transfers.rejectNext = false
		created.view.State = "Rejected"
		return independentprotocol.ResultRejected, "transfer_start_rejected"
	}
	return independentprotocol.ResultRecorded, "transfer_open"
}

func (transfers *transfers) snapshot(body independentprotocol.ItemSnapshot) (string, string) {
	target := transfers.find(body.TransferID)
	if target == nil || target.view.State != "Open" {
		return independentprotocol.ResultRejected, "transfer_not_open"
	}
	present := body.EvidenceState == independentprotocol.EvidencePresent && body.EvidenceReference != nil && *body.EvidenceReference != ""
	absent := body.EvidenceState == independentprotocol.EvidenceAbsent && body.EvidenceReference == nil
	if body.HandlingCaseID == "" || body.TransitID == "" || body.SnapshotRevision == 0 || !(present || absent) {
		return independentprotocol.ResultRejected, "invalid_snapshot"
	}
	target.view.ReceivedItems++
	return independentprotocol.ResultRecorded, "snapshot_recorded"
}

func (transfers *transfers) stop(body independentprotocol.TransferStop) (string, string) {
	target := transfers.find(body.TransferID)
	if target == nil || target.view.State != "Open" {
		return independentprotocol.ResultRejected, "transfer_not_open"
	}
	if target.view.ReceivedItems != target.view.DeclaredItems {
		target.view.State = "Incomplete"
		return independentprotocol.ResultRejected, "transfer_count_mismatch"
	}
	target.view.State = "Completed"
	return independentprotocol.ResultRecorded, "transfer_completed"
}

func (transfers *transfers) interrupt(owner *session) {
	for _, candidate := range transfers.order {
		if candidate.session == owner && candidate.view.State == "Open" {
			candidate.view.State = "Interrupted"
		}
	}
}

func (transfers *transfers) views() []TransferView {
	views := make([]TransferView, 0, len(transfers.order))
	for _, candidate := range transfers.order {
		views = append(views, candidate.view)
	}
	return views
}

type recordedRequest struct {
	kind        string
	payloadHash string
	result      string
	detail      string
}

// requestLedger makes consumer message identities idempotent per channel. A
// full ledger refuses new identities: forgetting one would let a reused
// identity with other content pass as new.
type requestLedger map[string]recordedRequest

func (ledger requestLedger) apply(envelope independentprotocol.Envelope, handle func() (string, string)) independentprotocol.RequestOutcome {
	if known, found := ledger[envelope.MessageID]; found {
		original := known.result
		if known.kind != envelope.MessageKind || known.payloadHash != envelope.PayloadHash {
			return independentprotocol.RequestOutcome{Result: independentprotocol.ResultConflict, Detail: "message_identity_reused", OriginalResult: &original}
		}
		return independentprotocol.RequestOutcome{Result: independentprotocol.ResultDuplicate, Detail: known.detail, OriginalResult: &original}
	}
	if len(ledger) >= requestLedgerCapacity {
		return independentprotocol.RequestOutcome{Result: independentprotocol.ResultRejected, Detail: "request_capacity_exhausted"}
	}
	result, detail := handle()
	ledger[envelope.MessageID] = recordedRequest{
		kind: envelope.MessageKind, payloadHash: envelope.PayloadHash, result: result, detail: detail,
	}
	return independentprotocol.RequestOutcome{Result: result, Detail: detail}
}
