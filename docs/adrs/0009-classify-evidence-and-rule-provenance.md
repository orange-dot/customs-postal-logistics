# ADR 0009: Classify Evidence And Rule Provenance

Status: Accepted (2026-08-10)

## Context

The product is informed by public standards, operator policy, interface
contracts, diagrams, operational documents, and legacy code. These sources do
not have equal authority. A real legacy behaviour may be an equipment fact, a
workaround, a defect, or an obsolete policy.

## Decision

Every executable rule and material architecture assertion carries an opaque
source reference and one source class:

- `NormativePublicSource` — law, regulation, or public standard;
- `ApprovedOperatorPolicy` — versioned policy approved by its owner;
- `VerifiedExternalContract` — a supported interface/schema variant;
- `SanitisedOperationalEvidence` — a physical or workflow fact derived from
  controlled evidence;
- `LegacyImplementationObservation` — behaviour observed only in old code; or
- `SyntheticAssumption` — a test or development value with no production
  authority.

Normative and operator rules may authorise decisions. External contracts define
boundary shape. Operational evidence may define physical behaviour. A legacy
observation is a compatibility hypothesis until corroborated; it cannot create
a legal rule or production threshold by itself. Synthetic assumptions are
never production defaults.

Rule provenance includes rule ID, jurisdiction, effective interval, version,
source class, source reference, and approval metadata where applicable.

The public repository stores only sanitised assertions and opaque references.
The mapping to private documents, hashes, raw captures, personal data,
credentials, infrastructure identifiers, and proprietary schemas stays in an
access-controlled evidence register outside version control.

## Consequences

The reconstruction can learn from real operations without preserving their
accidental compromises or disclosing sensitive material. Maintaining the
private-to-public evidence map becomes an operational responsibility.

