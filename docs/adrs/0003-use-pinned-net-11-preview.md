# ADR 0003: Use A Pinned .NET 11 Preview SDK

Status: Accepted (2026-08-10)

## Context

C# 15 union types materially improve exhaustive modelling of decision outcomes.
They are available in the installed .NET 11 preview SDK, but preview language
and runtime behaviour can still change.

## Decision

The greenfield repository targets `net11.0`, sets `LangVersion` to `preview`,
and pins the locally verified .NET 11 Preview 6 SDK in `global.json`. This
applies on `main`; a separate preview branch would add no protection to a new
repository whose domain model intentionally depends on the feature.

Preview SDK updates require the full build, union/null semantics tests, and
contract tests. The version pin may move within .NET 11 preview without a new
ADR when those checks pass.

No production-readiness claim may be made while the deployed runtime is an
unsupported preview. Production deployment requires either a supported .NET 11
release with passing compatibility tests or a new ADR accepting the preview
risk explicitly.

Official references:

- <https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-15>
- <https://devblogs.microsoft.com/dotnet/csharp-15-union-types/>

## Consequences

The core can use compiler-checked closed alternatives now. Builds are tied to a
specific prerelease toolchain, and upgrade checks are part of normal repository
maintenance.

