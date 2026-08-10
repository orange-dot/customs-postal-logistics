# ADR 0029: Exchange Inter-Center Data Around Dispatch Manifests

Status: Accepted (2026-08-10)

## Context

Items and containers can move between centres while wide-area links are
unavailable and while control information is still evolving. Copying centre
databases or issuing synchronous cross-centre calls would couple local
machinery to the network and would leave duplicate, partial, and out-of-order
delivery undefined.

A transfer normally concerns a dispatch and its containers, not a sequence of
unrelated item calls. Item-level exceptions still have to be expressible when
a manifest and physical receipt disagree.

## Decision

Centres exchange versioned messages through durable store-and-forward ports.
The primary transfer aggregate is a `Dispatch` identified by `DispatchId`, with
sender, intended receiver, containers, manifest entries, applicable network
plan, and custody facts. An entry correlates the network journey and available
postal identity without using the postal barcode as the message key. Item-level
amendments, discrepancies, control directives, and retrieval outcomes are
separate correlated messages rather than destructive manifest edits.

Each Center Runtime uses a transactional outbox, or an equivalent atomic
ledger, when publishing a local fact. Each receiver uses a durable inbox and
deduplicates by stable source-qualified `MessageId` across supported contract
versions while recording the version used to decode it. The duplicate-delivery
audit is retained. Delivery is at least once; consumers must be idempotent.

Every network envelope is source-authenticated, integrity- and replay-protected,
and confidential in transit. Receivers validate the active trust and contract
package before applying it. Failed authentication, tampering, an untrusted
source, or an unsupported version is retained as a security/contract failure
and cannot contribute a business fact. Concrete cryptographic and transport
technology is a later implementation decision.

Ordering is defined per dispatch and, where necessary, per postal journey.
There is no global event order across centres. Messages carry source action
time, publication time, sequence or predecessor semantics, schema version, and
source attribution so a receiver can detect gaps and defer unsafe projection.
Corrections refer to the fact they correct; they do not replace history.

The sender is authoritative for dispatch preparation and confirmed departure
facts. The receiver is authoritative for arrival, identification, discrepancy,
and receipt facts. A network projection may reconcile these statements but
cannot rewrite either centre's physical history.

Control and retrieval directives remain attributed to their original
authorised source. Exchange infrastructure may authenticate, relay, persist,
deduplicate, and acknowledge them, but it cannot create, broaden, or mark them
physically executed. Delivery acknowledgement is not control fulfilment.

Messages carry the minimum data needed for routing, custody, control, and
reconciliation. Raw images, unrestricted documents, private infrastructure
data, and full centre databases are not replicated by default. Any additional
data class requires an explicit purpose, retention policy, access policy, and
contract version.

## Consequences

Inter-centre operation tolerates long disconnection, duplicate delivery, and
replay without blocking local lines. Consumers need explicit gap,
reconciliation, retention, and poison-message handling, and global views are
eventually consistent.

## Verification

Contract tests cover duplicate, missing, reordered, replayed, amended, and
unsupported-version messages, plus tampered and untrusted envelopes. End-to-end
tests disconnect both sender and receiver, reconnect them in different orders,
and prove that one physical fact is applied idempotently. Data-class tests
reject undeclared payload categories.
