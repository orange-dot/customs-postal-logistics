# ADR 0012: Use Date-Effective SDR Rates

Status: Accepted (2026-08-10)

## Context

Some postal and customs thresholds are expressed in Special Drawing Rights.
The applicable conversion depends on currency, value date, jurisdiction, rate
source, and revision. Using a current value for an earlier decision would make
replay incorrect.

## Decision

The domain receives a `DateEffectiveRate` value through a rate port. A lookup
includes source and target units, requested effective date, jurisdiction or
policy scope, and rate kind. A successful value includes the rate, source
reference, publication/effective interval, retrieval time, and version.

Lookup outcomes explicitly distinguish available, unavailable, unsupported,
stale, and conflicting data. No rate is hard-coded into decision logic and no
nearest/current rate is substituted silently.

The applied rate metadata is persisted with the decision. When a rate is
required and no acceptable value exists, the value-dependent decision remains
unresolved and automatic release is prohibited.

## Consequences

Historical decisions are reproducible and rate failure is visible. A production
rate provider, cache policy, and freshness policy remain deployment
capabilities.

