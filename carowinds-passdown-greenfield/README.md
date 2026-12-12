# Carowinds Operations

Local-first Windows 11 x64 desktop application for Carowinds Admissions: Dashboard, Operations
Calendar, Associate Passdown, Products and Pricing, Operational Notes, Finalized History, Personal
Sync, PDF preview/printing and verified updates. Internal project namespace: `Carowinds.Passdown`.
Internal repository — not a public product.

## Repository layout

The Git root is the parent folder; this application directory holds everything below.

| Path | Contents |
|---|---|
| `CarowindsPassdown.slnx`, `Directory.Build.props` | Solution; single source of version and target framework |
| `src/` | Domain, Application, Infrastructure, Documents, Desktop (Avalonia), Updater |
| `tests/` | One xUnit project per production layer (UI tests are Avalonia headless) |
| `fixtures/` | Synthetic official-source fixtures for offline contract tests |
| `tools/` | Update signing, updater test harness/offline stager, perf benchmarks, visual fixtures, research |
| `packaging/windows/` | Portable release scripts, tester guide, third-party licenses |
| `docs/` | Architecture, phase and release records — see [docs/README.md](docs/README.md) |
| `artifacts/` | Generated release output (ignored by Git; published artifacts are immutable) |

## Authority

1. [AGENT_BUILD_SPEC.md](AGENT_BUILD_SPEC.md) — product requirements and acceptance criteria.
2. Development contracts and rules — summarized in [docs/architecture.md](docs/architecture.md) and its subsystem guides (see "Claude Code" below).
3. [docs/architecture.md](docs/architecture.md) — current implementation, verified against source.
4. Phase and release records — historical evidence.

## Build and test

Requires the .NET SDK for the target framework in `Directory.Build.props`.

```bash
dotnet build CarowindsPassdown.slnx -c Release
```

Deterministic test partitions (including the six real-window UI classes run alone) are listed in
[docs/architecture/testing-and-performance.md](docs/architecture/testing-and-performance.md#deterministic-test-commands). Live-website tests
(`Category=LiveSmoke`) are opt-in only. Repository guards in
`tests/Carowinds.Passdown.Infrastructure.Tests/RepositoryGuards` check the project dependency graph,
documented schema versions, documentation links/paths, archived-document integrity and phase-record
maintenance statuses. Release packaging follows
[docs/release-strategy.md](docs/release-strategy.md); never rebuild a published version.

## Claude Code

Claude Code instruction files (`CLAUDE.md` files, the `.claude` folder's rules and skills) are local to
the developer's machine and are not tracked in this repository (owner decision, 2026-12-11; they are
ignored by `.gitignore`). Nothing in the build, tests, guards or release packaging needs them: a clean
clone builds, tests and packages from the tracked files alone. Removing them from tracking does not
erase them from earlier commits, tags or published source archives.

## Repository hygiene

macOS metadata, generated test/IDE output, build output and the repo-root `artifacts/` folder are
ignored, as are databases, logs, `.env` files, signing-key containers and `LOCAL-ONLY-*` test packages
(Phase 38A). No `.DS_Store` file is tracked any more (removed in `edd7a79` and `7c2027e`). Ignoring a
file never untracks one that is already committed; removing anything from the index (`git rm --cached`)
needs the owner's approval.
