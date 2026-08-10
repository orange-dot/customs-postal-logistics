# ADR 0011: Keep Classification Advisory

Status: Accepted (2026-08-10)

## Context

Commodity classification can use declared descriptions, contents, prior
records, and nomenclature data, but ambiguous language and incomplete evidence
make an automatic code unsafe as a legal conclusion.

## Decision

Classification is a workflow, not an autonomous authority. The system may
produce ranked proposals with rule/nomenclature version, matched evidence, and
an explanation. An authorised operator accepts, changes, or declines a
proposal.

The audit record retains the proposals shown, the final classification, the
operator identity and role, effective time, evidence references, and reason for
an override. The final value is distinct from a suggestion and can be revised
only through another attributed action.

No item is released solely because a classifier produced a code or confidence
score. Machine learning is not part of the first baseline; adding it requires
an evidence, evaluation, drift, and human-oversight ADR.

## Consequences

The product can assist operators without claiming legal authority. Operator
workflow and audit storage are required before classification assistance is
useful.

