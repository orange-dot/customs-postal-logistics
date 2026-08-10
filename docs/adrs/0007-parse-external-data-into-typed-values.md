# ADR 0007: Parse External Data Into Typed Values

Status: Accepted (2026-08-10)

## Context

External contracts contain strings, nullable values, numeric codes, and
quantities whose meaning depends on a unit or scheme. Passing those primitives
into decision logic permits invalid combinations and conflates missing data
with malformed data.

## Decision

Adapters parse external values into immutable domain types before invoking
decision logic. Identifiers carry their scheme; weight, length, money, time,
country, jurisdiction, and policy version have explicit types and units.

Parsing is separate from policy validation. Each parser has an
operation-specific outcome that distinguishes at least absent, malformed,
unsupported, and parsed values where those distinctions are possible.

A physically observed item is not discarded because its external identifier
cannot be parsed. Line Handling creates or retains its technical `TransitId`,
records the failed read, and routes it to an exception path. The system never
mints a fake postal identifier to make the model convenient.

Raw DTOs and strings may be retained in access-controlled evidence storage, but
they do not become domain state without successful parsing.

## Consequences

Decision functions operate on meaningful values and invalid data is handled at
an explicit boundary. Adapters carry more mapping code and require contract
fixtures.

