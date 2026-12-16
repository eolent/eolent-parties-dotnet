# AGENTS.md

Guidance for AI coding agents (and humans) working in this repository. The module itself has its own guide, [`src/Eolent.Parties/AGENTS.md`](src/Eolent.Parties/AGENTS.md): read both.

## What this repository is

The C# implementation of the **Parties** add-on module of Eolent (hub [ADR 0013](https://github.com/eolent/eolent/blob/main/docs/adr/0013-add-on-modules.md)). The specification lives in the hub, [eolent/eolent](https://github.com/eolent/eolent): the PRD `docs/prd/parties.md`, the ERD `docs/erd/parties.md`, the API conventions and the ADRs. When this code and the specification disagree, the specification wins, and the fix is a pull request in one of the two repositories, not a silent difference.

The kernel is **not** here: this repository uses the released `Eolent.Kernel*` packages from nuget.org (from [eolent-dotnet](https://github.com/eolent/eolent-dotnet)), like any application. Something the module needs from the kernel is a change in eolent-dotnet first, released, then taken here by raising `EolentKernelVersion`.

## Layout

```
Eolent.Parties.sln
global.json                 SDK version
Directory.Build.props       shared settings, package metadata, the one version of this repository's packages
Directory.Build.targets     the layer rules: the Eolent.Architecture package in every src project
Directory.Packages.props    central package management: every dependency version, only here; EolentKernelVersion is the kernel release this builds on
nuget.config                nuget.org only
allowed-licenses.json, license-*.json   the licence scan of ADR 0005 (the same lists as the kernel's)
src/Eolent.Parties/         the module: five layer projects and the package Eolent.Parties (see its AGENTS.md)
tests/Eolent.Parties.Tests  the module's tests, the architecture rules (ArchitectureTests) and the data contract on real databases (DatabaseTests)
tests/Shared/PartiesContract  the data contract: what the database enforces for the module
openapi/parties.v1.json     the OpenAPI description of the module (golden file, OpenApiTests); the React implementation generates its types from it
build/                      the package checks and the release gate, as in the kernel
```

## Versions

- One version for every package of this repository (`<Version>` in `Directory.Build.props`), and the `version` of `module.json` equals it (hub ADR 0004 as amended by ADR 0013: lockstep per repository).
- `EolentKernelVersion` in `Directory.Packages.props` is the kernel release this builds against. While the major version is `0`, a version of Parties supports one kernel minor: `0.2.x` of Parties needs a `0.2` kernel. The hub's module catalog (`modules/catalog.json`) records the range.
- One version for all of Eolent (hub ADR 0013, amended): the module is released with every kernel release, with the kernel's version, even when nothing in it changed, and its .NET and React implementations release together. A fix between two kernel releases takes the kernel's version with one more number (`0.2.0-alpha.6.1`), which sorts after it and before the next kernel release. So `EolentKernelVersion` equals `<Version>` at a release.

## Tests

- `dotnet test --filter "Category!=Database"`: the module's tests (use cases with the stores in memory, the HTTP surface on a test host, the generated manifest operations) and `ArchitectureTests`, which apply the published `Eolent.Architecture` rules to this repository.
- `dotnet test --filter "Database=postgresql"` and `"Database=sqlserver"`: `DatabaseTests` runs `PartiesDataContract` on a real database, through `PostgreSqlTestServer` and `SqlServerTestServer` of the kernel's test packages. Docker must run. Every class that needs a database carries `[Trait("Category", "Database")]` and `[Trait("Database", "<name>")]`; CI selects by them.
- Every test of a PRD requirement says so with `[Trait("requirement", "C1")]`; CI runs the hub's `scripts/requirements-check.mjs` and fails on a requirement without a test.
- After changing an endpoint run the tests with `EOLENT_UPDATE_MANIFESTS=1` (they rewrite the `operations` of `module.json`), build, and run them again; then with `EOLENT_UPDATE_OPENAPI=1`, which rewrites `openapi/parties.v1.json`, the golden OpenAPI description that eolent-parties-react generates its types from. Commit both. The file is generated, never edited by hand: what is wrong in it is fixed in the kernel's OpenAPI generation, released, and taken here by raising `EolentKernelVersion` and running the update again; review that diff as a change of the contract the React implementation is generated from. `info.version` (`1.0.0`) is the version of the `v1` API, independent of the package version.

## Rules

1. Warnings are errors. Do not suppress an analyzer to make the build pass; fix the code.
   Formatting is part of it: run `dotnet format` before pushing. The CI job `format` fails a pull request whose code `dotnet format whitespace` or `dotnet format style` would change (CONTRIBUTING.md).
2. Target `net10.0`. SemVer with prerelease tags `-alpha.N`, `-beta.N`, `-rc.N`.
3. A new NuGet dependency must be permissive (hub ADR 0005). Add its version to `Directory.Packages.props` only. The `licences` check fails on a licence that is not in `allowed-licenses.json`.
4. Sign off every commit (`git commit -s`); the DCO check rejects unsigned commits.
5. Never commit secrets, credentials, tokens or personal data. Sample data uses invented names and the domains `example.com`, `*.example` and `*.test`.
6. Keep pull requests small and tied to one plan item.
7. This repository is public. A file, test or commit message names no customer, employer, internal project or private repository, and holds no path of a machine.
8. Before you build a new feature, check the hub's [list of planned commercial add-ons](https://github.com/eolent/eolent/blob/main/docs/free-and-commercial.md#planned-commercial-add-ons). A feature on it is not added to the open-source repositories; tell the person you work for instead (hub [ADR 0028](https://github.com/eolent/eolent/blob/main/docs/adr/0028-commercial-features-and-contributions.md)). If you cannot read the list, ask that person before you build the feature.

## Standards

ReviewBot holds pull requests here to the rules the hub generates from its ADRs; see the comments of [`.reviewbot.yaml`](.reviewbot.yaml). Releases: [`docs/releasing.md`](docs/releasing.md).

## Checks before proposing a change

```bash
dotnet format           # then commit what it changed; CI checks with --verify-no-changes
dotnet build
dotnet test --filter "Category!=Database"
dotnet tool restore && dotnet restore && dotnet nuget-license -i Eolent.Parties.sln -t -a allowed-licenses.json -mapping license-url-mappings.json -override license-overrides.json -ignore license-ignored-packages.json -o Table
```
