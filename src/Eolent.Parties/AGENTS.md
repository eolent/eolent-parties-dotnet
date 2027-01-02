# AGENTS.md: the Parties module

Guidance for AI coding agents (and humans) working on this module. Read the repository's root `AGENTS.md` first (this module has a repository of its own, eolent-parties-dotnet, and uses the kernel as packages); this file only adds what is specific to the module.

## What the module is

A module of Eolent (ADR 0004 layout): companies (legal entities and real people acting as one), their addresses and further registration numbers, and (in later steps) people, memberships and the reporting hierarchy. Other modules point at a company by id and read it through `ICompanyLookup` in the Contracts project (ADR 0009). The PRD is `docs/prd/parties.md` and the ERD `docs/erd/parties.md` in the hub, eolent/eolent; **the PRD and the ERD come first; the code follows them.**

What is built is what has tests: every test names the PRD requirement it proves with `[Trait("requirement", "C1")]`, and CI runs the hub's `scripts/requirements-check.mjs`, which fails on a requirement with no test (the one exception, D4, is listed in the workflow with its reason).

A tax number is compared by its comparison form (`PartyText.TaxKey`, C6): `Company.TaxKey` follows the number and the country, `TaxClaim` marks the one company that holds it. Data steps of an upgrade are the SQL of `PartiesUpgrade`, which the application puts into its migration; a new one is added there, portable to both databases, repeatable, and tested in the data contract.

Decisions of the build (to confirm): the one-primary-address rule uses a nullable marker column in a unique index (portable on both databases, equivalent to the ERD's partial index); moving the primary flag takes two saves, old flag first, so an interrupted move leaves no primary rather than two; removing the primary address promotes the oldest remaining one; the list's `q` search is not paged.

## Layout

| Project | Holds | May use |
|---|---|---|
| `Eolent.Parties.Domain` | entities and their rules | the kernel |
| `Eolent.Parties.Contracts` | what other modules may use: lookups and events | nothing |
| `Eolent.Parties.Application` | use cases, validators, store interfaces | Domain, Contracts, the kernel |
| `Eolent.Parties.Infrastructure` | the EF Core model and stores | Application, Domain, Contracts |
| `Eolent.Parties.Api` | `module.json`, `PartiesModule`, endpoints | Application, Infrastructure, Contracts |
| `Eolent.Parties` | the package that references the layers | |

The architecture tests (`tests/Eolent.Parties.Tests/ArchitectureTests.cs`, the published `Eolent.Architecture` rules) and the banned-API analyzer fail a build that breaks these rules. Another module is used through its `Contracts` project only, and only if `module.json` lists it under `dependencies` (ADR 0009).

## How to add things (do it in this order)

1. **A property of an entity**: Domain (the property), Infrastructure (`PartiesModel`: type, length, index), Application (the validator and the DTOs), Api (the response record and the endpoint). Update the PRD requirement and the ERD first.
2. **A new entity**: copy the pattern of `Company` (entity, store interface and EF store, service, validator, endpoints, manifest entity and permissions). The entity name in `module.json` must match the class name; a tenant-scoped entity must implement `ITenantScoped`.
3. **An operation**: declare it once with `EolentOperation` in `PartiesEndpoints`, add its permission to `module.json`, then run the module's tests with `EOLENT_UPDATE_MANIFESTS=1` (they rewrite `operations`), build, and run them again.
4. **An event**: add it to `module.json` (`events`, direction `publishes`, with `entity`), and create it through `IOutbox.Publish` inside the use case so it is saved with the change.
5. **A permission or feature**: only in `module.json`, with the module's PascalCase prefix; check it with `RequirePermission` on the endpoint.

## Rules that are easy to break

- Never use `Guid.NewGuid()` for an entity or an event; use `IIdGenerator`.
- Never write `TenantId` yourself, and never use `IgnoreQueryFilters()` outside tests (the Infrastructure layer bans it).
- Never set `Version` yourself; the data layer does. A change endpoint must call `CheckIfMatch` before it looks at the body.
- Do not reference another module's tables, entities or Infrastructure. Use its `Contracts` lookups, and keep only its ids in your tables.
- A document that must not change after it is issued takes a snapshot of what it needs from other modules (ADR 0009, rule 4).
- The module ships no migrations: the application owns them (`docs/data-layer.md` of eolent-dotnet).

## Import

`PartiesImports` (Api) declares what a row of an imported company or person is (hub `spec/import.md`); the kernel does the rest. A row is the body of the create request and goes through the create use case, so a new rule of a create holds for imports without a change here. A new property of a create request is a property of a row at once. The key that skips an existing record is the registration number with its country, and the e-mail address of a person. A create that gets an effect outside the unit of work (a message, a file, a call) may not stay importable. The import needs real transactions, so its tests (`ImportContract`) run on PostgreSQL and SQL Server only.

## What the platform does for you (so you do not write it again)

- **Idempotency**: `.Idempotent()` on an endpoint makes the platform read the `Idempotency-Key`, replay the stored response for a repeat, and refuse a reused key with another body. The claim is saved in the same transaction as the work, which is why a use case must save through `IUnitOfWork.CommitAsync`: an idempotent endpoint whose use case saves any other way is not protected (the platform logs a warning).
- **Concurrency**: `.RequiresIfMatch()` and `.EmitsETag()` declare the contract; the endpoint calls `CheckIfMatch` and `SetETag`, the data layer sets `Version`.
- **Tenant isolation, audit and the outbox** come from the data layer and the unit of work.

## Tests

`dotnet test tests/Eolent.Parties.Tests`. Write the rules as tests of the use cases with the store replaced by a list in memory (see `CompanyServiceTests`); add a test on a real database for anything the database enforces (unique indexes, constraints) in `tests/Shared/PartiesContract`, which `DatabaseTests` runs on PostgreSQL and SQL Server. Name each test after the PRD requirement it checks.

The store tests of the template run on the in-memory provider: they do not check how a query is translated or how the database compares text and ids. Text search (`Contains`) follows the database collation: on SQL Server it is usually case-insensitive and on PostgreSQL case-sensitive, so decide the rule you want and normalise in the store. The kernel's data tests check the patterns the template uses (paging by sort value and id) on a real PostgreSQL and SQL Server (`KeysetPagingContract` in eolent-dotnet); add a test to `PartiesDataContract` for any other query shape you introduce.
