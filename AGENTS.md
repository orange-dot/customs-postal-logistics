# Repository Guidelines

## Start Here

Read `README.md`, `docs/architecture.md`, `docs/adr-closure.md`, and
`docs/adrs/index.md` before changing architecture or adding code. Accepted ADRs
are binding until superseded by a new ADR.

## Architecture

- Keep registration, line handling, x-ray, customs control, and downstream
  handoff as distinct bounded concerns inside one product.
- Keep domain decisions deterministic and move I/O into adapters/hosts.
- Give mutable physical line state one logical writer per line.
- Never infer release from missing, stale, ambiguous, or uncorrelated data.
- Use one public domain or contract type per file; generated code is exempt.

## Evidence And Security

Treat the entire tracked tree and Git history as public. Private operational
material is evidence, not source to copy. Do not commit raw documents, legacy
source, personal data, packet captures, infrastructure identifiers, equipment
register maps, proprietary schemas, or credentials. Public docs may contain
only sanitised behaviour and opaque evidence references.

## Validation

Run `python3 scripts/validate_docs.py` after documentation changes. Before any
public commit from the lab workspace, also run:

```bash
python3 plugins/public-sanitizer/scripts/scan_public_sanitizer.py \
  --repo workspace/product/customs-postal-logistics
```

Keep native build and test commands current, and keep verification counts out
of prose unless produced by the referenced run.

The product contracts and host scaffolding use the pinned .NET SDK. The
non-production simulator module uses Go 1.26.12. Validate implementation work
from the repository root with:

```bash
dotnet build CustomsPostalLogistics.sln -m:1
dotnet run --project tests/ArchitectureChecks/ArchitectureChecks.csproj
cd simulator && go test ./...
python3 scripts/run_simulator_gate.py
```

Do not add a product reference to `simulator/`, import Go simulator types into
product contracts, or move Center Runtime sequencing into the plant.
