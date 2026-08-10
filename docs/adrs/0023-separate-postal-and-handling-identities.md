# ADR 0023: Separate Postal And Handling Identities

Status: Accepted (2026-08-10)

## Context

The integrated domain handles item identifiers from several postal schemes,
registration aliases, and separate bag/container identifiers. Identifiers can
be unreadable, corrected, or reused over time. Treating an S10 barcode as the
only parcel identity and global event-stream key would join unrelated histories
and exclude valid traffic.

## Decision

`PostalItemIdentifier` is a closed, scheme-aware external value. Supported
cases may include UPU S10 and approved national/operator schemes. The
registration contract's canonical barcode and original barcode are represented
as typed roles or aliases, not interchangeable strings.

`ContainerIdentifier` is a separate union for bags, receptacles, containers,
and other transport units. It cannot be passed where an item identifier is
required.

The product generates two technical identifiers:

- `HandlingCaseId` for one controlled handling episode, whether or not postal
  identity and registration have resolved yet; and
- `TransitId` for each physical induction.

They are correlation keys, not postal identities and are never printed or
reported as such. Persistent handling history is partitioned by
`HandlingCaseId`; external identifiers are indexed attributes rather than the
history key. If event streams are later adopted, they follow the same rule. A
refeed keeps the case and creates a new transit.

Identity resolution considers distinct open handling cases, not the number of
raw barcode hits. Identifier reuse starts a new case through an explicit
admission/reconciliation process. No guessed 12- or 24-month window and no
barcode-generation suffix is used to manufacture global uniqueness.

An unreadable item retains its handling case and transit and takes an exception
route. The product never mints a fallback postal identifier.


## Consequences

The model supports real postal identifier diversity, aliases, re-induction, and
reuse without corrupting history. Storage and APIs must carry both technical
correlation and external identity explicitly.
