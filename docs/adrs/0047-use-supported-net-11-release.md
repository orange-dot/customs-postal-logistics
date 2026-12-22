# ADR 0047: Use The Supported .NET 11 Release

Status: Accepted (2026-12-22)

## Context

ADR 0003 selected a pinned .NET 11 preview SDK because C# 15 union types were
available only there. It allowed the pin to move within the preview without a
new ADR and required a supported .NET 11 release, with passing compatibility
tests, before any production-readiness claim. .NET 11 and C# 15 are now
generally available and supported.

## Decision

The product targets `net11.0` with `LangVersion` set to `15.0` and pins a
supported .NET 11 SDK in `global.json`. Prerelease SDKs are not accepted. The
SDK, runtime image, EF Core packages, and `dotnet-ef` tool use supported
releases, and every location that names the SDK version names the same one.

The pin may move to a later .NET 11 servicing release without a new ADR when
the checks below pass. Moving to another major version, or back to a preview
SDK or language version, requires a new ADR.

Exact versions live in build manifests, not in decision records. The Go patch
version named by ADR 0041 records the version pinned at that time; the current
one is in `simulator/go.mod`, and moves within the same Go minor release follow
the same rule.

Container parent images stay pinned by digest. Alpine packages upgraded over a
parent image declare a minimum patched version instead of an exact one, because
the distribution removes superseded package builds and an exact pin eventually
makes the image impossible to build.

This decision supersedes ADR 0003's selection of a preview SDK and preview
language version, and its preview-only rule for moving the pin. ADR 0003's
choice of .NET 11 and C# 15 union types remains in force.

## Consequences

The unsupported-preview barrier to a production claim is removed. That is not
itself a production-readiness claim; the remaining evidence boundaries are
unchanged. Image builds receive newer patched Alpine packages without a source
change, so two builds of one revision can differ in those packages; the
generated SBOM records what each image contains.

## Verification

The CI quality lane checks the exact SDK, locked restore, build, pending EF
model changes, architecture and domain checks, and known vulnerabilities. The
container gate records an SBOM for each image and rejects High and Critical
findings. The Slice 1 and Slice 5 gates exercise the resulting binaries.
