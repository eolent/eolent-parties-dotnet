# Changelog

Every released version of the `Eolent.Parties*` packages, newest first. While the version is `0.x` a breaking change is allowed but must be recorded here (hub ADR 0004).

## Unreleased

**Upgrade:** add a migration (`eolent migrations add UpgradeParties`) and put the module's data steps into it, after the new columns are added:

```csharp
foreach (var statement in Eolent.Parties.Infrastructure.PartiesUpgrade.Statements)
{
    migrationBuilder.Sql(statement);
}
```

The migration adds:

- the table `parties_company_number` (PRD C8);
- two columns of `parties_company`, `TaxKey` and `TaxClaim`, with a unique index over the tenant and `TaxClaim` and an index over the tenant and `TaxKey` (PRD C6). The data step fills them; companies that share a number stay as they are, the oldest of them holds it.

- three nullable columns of `parties_company`: `TradeName`, `TaxRegime` and `StateRegistration` (PRD C1).

The data steps also clear the position of the memberships of people erased before (PRD D6). Those rows get a new version; no event is published.

Audit entries written by earlier versions are not changed: the log is append-only, so they keep the values they recorded, also those of records that are erased.

### Changed

- **A search of companies and people says when it is cut.** `q` on `GET /api/v1/companies` and `/people` is now a condition of the list: it pages with `cursor` and `nextCursor`, counts with `includeTotal`, and its matches are ordered as the list is, newest first (before: by name, one page, `nextCursor` always `null`). `ListAsync` and `CountAsync` of the stores and services take the search text; `SearchCompaniesAsync` and `SearchPeopleAsync` of the services are removed. The search of the module's Contracts is as before.

### Added

- **`load check` compares the numbers and addresses of a load in the form the module stores them** (without punctuation, in lower case).
- **Loading an old system** (hub `spec/load.md`): the new package `Eolent.Parties.Load` registers, in a load program, how companies, further addresses, people, relationship names and memberships are written (`services.AddPartiesLoadWriters()`, after `AddEolentLoad()`). What the database cannot hold is refused; a rule it does not enforce is marked and the row is loaded as it is; an erased legacy id is never loaded again. No route, no event and no migration of this module; the application needs the tables of the kernel's load. A plan of a load names the old rows that would be refused for a registration or tax number, a person's e-mail address or a relationship code that another has, compared as the values are stored. A loaded company takes its trade name, tax regime and state registration.
- **Import of companies and people** (hub `spec/import.md`, ADR 0041): `POST /api/v1/companies/actions/import` (`Parties.Companies.Import`) and `POST /api/v1/people/actions/import` (`Parties.People.Import`), each with the permission of the create. A row is the body of a create and is made by the same rules, also between two rows of one request; `dryRun` checks and writes nothing. A company that exists with the same registration number in its country, and a person with the same e-mail address, is skipped. A company names its person as `person`, the e-mail address. Further addresses, further numbers and memberships cannot be imported. No migration.
- **One address on a create of a company** (C2): `POST /api/v1/companies`, and so a row of the import, takes `addressLine1`, `addressLine2`, `addressCity`, `addressPostalCode`, `addressRegion` and `addressCountry`. When any is filled the company gets that address as its primary registered office, in the same transaction; a refusal names the field (`/addressCountry`). Code that constructs `CreateCompany` positionally is unchanged; deconstructing it takes six more values. No migration.
- **A company has a trade name, a tax regime and a state registration** (PRD C1): optional free text on create, change, the answers and `IPartyWriter`; cleared by erasure; their values are not written to the audit log. They are not searched, not part of the lookup and not copied into documents.
- **One VAT number only once per tenant, however it is written** (PRD C6). Tax numbers are also compared in a form that always starts with a country's VAT prefix (`CZ12345678` and `12345678` of a Czech company are one number). A second company is refused with `Parties.Company.TaxNumberExists` and the first company's id, on a create and on a change of the number or the country; the number is stored and returned as typed. The search finds a tax number with and without its prefix, and `filter[duplicateTaxNumber]=true` on the company list shows the companies that share one from before.

- **Further registration numbers of a company** (PRD C8): `vat`, `tax`, `eori`, `lei`, `gln`, `dataBox` and `other`, with `POST`, `PATCH` and `DELETE` under `/api/v1/companies/{companyId}/numbers` (`Parties.Companies.Update`, `If-Match`). The company response carries `numbers`, `CompanyInfo.Numbers` carries them to other modules, the search finds them, and erasure removes them. New codes: `Parties.Company.NumberExists`, `.NumberTypeExists`, `.NumberRaced`, `.NumberTypeRaced`. A `vat` number is compared with every tax number (C6).
- **A company of a natural person is linked to its person where it is entered** (PRD C7). The create of a company (HTTP and `IPartyWriter`) takes `personId`, with the refusals a change has. The company response carries `personId`.

### Changed

- **Nobody is put or kept under a membership that ends before theirs** (PRD M6). Creating a membership under an ended manager, changing the manager to one, ending the report later than its manager or reopening it left it in force under a membership that is not; each is refused with `Parties.Membership.ManagerEnded`. Reports that are already so stay as they are. **Calls that were accepted before are refused**, so an integration that writes memberships handles the new code.
- **Erasing a person clears the position of their memberships**, current and ended, also when the person is erased through the linked company (PRD D6), and publishes `parties.membership.updated` for each. A position can no longer be written on a membership of an erased person (`Parties.Person.Erased`, field `position`). The erase operations run in a serialisable transaction, and `ErasureService` takes an `IMembershipStore`; a custom one implements `GetPositionedAsync`.
- **Linking a company to a person needs `Parties.People.Read`** besides the permission of the company operation, on a create and on a change. Grant it to whoever links.
- `CreateCompany` and `NewCompany` have a new last parameter `PersonId`, `CompanyResponse` a new property, and `CompanyService` takes an `IPersonLinkGuard`.
- The message of `Parties.Company.PersonNotActive`, which was missing, is in every language.
- The messages of `Parties.Company.TaxNumberExists` and `.TaxNumberRaced` no longer say "in this country".
- **Breaking for an own `ICompanyStore`:** `FindByTaxKeyAsync` and `IsTaxClaimedAsync` are new, and `ListAsync`, `SearchAsync` and `CountAsync` take `duplicateTaxNumber`; for further numbers `FindByVatKeyAsync`, `FindByNumberAsync`, `AddNumber` and `RemoveNumber` are new.

### Fixed

- **Breaking for a client that compares `pointer`: the pointer of a refusal is a JSON Pointer.** Refusals made by the module's own rules sent `pointer` without the leading slash (`companyId`, `lastName`); they send `/companyId` and `/lastName`, as the refusals of the validators and the [error format](https://github.com/eolent/eolent/blob/main/spec/error-format.md) do. A client that compares the pointer as text must change: match `/companyId`, or accept both forms while it also talks to an earlier version. The screens of `@eolent/parties` accept both.
- **A refused value names its field.** The refusals of a further number's value, of a tax or registration number that is too long, of a person on a company that is not a natural person, of a name that is too long and of `validTo` before `validFrom` had no `pointer`, so a form could not show them at the field.
- **The audit log no longer holds the personal facts of a party** (PRD D3). An entry now says that a company's name, registration number or tax number, a line, city, postal code or region of an address, or the position of a membership was set or changed (`redacted`), and not its value. It holds for every kind of company. The facts of a person were already kept out.

## 0.2.0-alpha.20

**Upgrade from `0.2.0-alpha.19`:** this version needs the kernel `0.2.0-alpha.20` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.20` in `Directory.Packages.props`, then restore. The module has no schema change, and its routes and description (`openapi/parties.v1.json`) are unchanged.

### Changed

- **Built on the kernel `0.2.0-alpha.20`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). No change of its own since `0.2.0-alpha.19`: released with the kernel at its version.
- The `HUB_REF` pins of the continuous integration checks moved to the hub commit the kernel `0.2.0-alpha.20` was released with.

## 0.2.0-alpha.19

**Upgrade from `0.2.0-alpha.18`:** this version needs the kernel `0.2.0-alpha.19` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.19` in `Directory.Packages.props`, then restore. The module has no schema change, and its routes and description (`openapi/parties.v1.json`) are unchanged.

### Changed

- **Built on the kernel `0.2.0-alpha.19`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). Released with every kernel release at the kernel's version (hub ADR 0024); no change of its own.
- The `HUB_REF` pins of the continuous integration checks moved to the current hub main.

## 0.2.0-alpha.18

**Upgrade from `0.2.0-alpha.17`:** this version needs the kernel `0.2.0-alpha.18` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.18` in `Directory.Packages.props`, then restore. The module has no schema change, and its routes and description (`openapi/parties.v1.json`) are unchanged.

### Added

- **The module's messages in ten more languages:** German, Spanish, French, Italian, Brazilian Portuguese, Polish, Dutch, Slovak, Japanese and Simplified Chinese (`i18n/*.json`), machine drafts that are unreviewed. The continuous integration check of the languages now expects all twelve.

### Changed

- **Built on the kernel `0.2.0-alpha.18`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024).
- The continuous integration now checks this module's manifest against the API path registry of the hub, so a route, operation id, permission, event or error code that clashes with the kernel or another add-on fails the build.

## 0.2.0-alpha.17

**Upgrade from `0.2.0-alpha.15`:** this version needs the kernel `0.2.0-alpha.17` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.17` in `Directory.Packages.props`, then restore. The module has no schema change, and nothing in the module itself changed between `0.2.0-alpha.15` and this version. `0.2.0-alpha.16` was never released for this module.

### Changed

- **Built on the kernel `0.2.0-alpha.17`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). The kernel's people lookup moved from `GET /api/v1/people` to `GET /api/v1/user-lookup` in that version, because it clashed with the `/api/v1/people` route of this module. The routes of this module are unchanged, and so is the description (`openapi/parties.v1.json`).

## 0.2.0-alpha.15

**Upgrade from `0.2.0-alpha.14`:** this version needs the kernel `0.2.0-alpha.15` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.15` in `Directory.Packages.props`, then restore. The module has no schema change, and nothing in the module itself changed between `0.2.0-alpha.14` and this version.

### Changed

- **Built on the kernel `0.2.0-alpha.15`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). The description (`openapi/parties.v1.json`) did not change.

## 0.2.0-alpha.14

**Upgrade from `0.2.0-alpha.13`:** this version needs the kernel `0.2.0-alpha.14` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.14` in `Directory.Packages.props`, then restore. The module has no schema change, and nothing in the module itself changed between `0.2.0-alpha.13` and this version.

### Changed

- **Built on the kernel `0.2.0-alpha.14`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). The description (`openapi/parties.v1.json`) did not change.

## 0.2.0-alpha.13

**Upgrade from `0.2.0-alpha.9`:** this version needs the kernel `0.2.0-alpha.13` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.13` in `Directory.Packages.props`, then restore. The module has no schema change. `0.2.0-alpha.10`, `-alpha.11` and `-alpha.12` were never released for this module; the kernel's versions in between are covered by this one.

### Added

- **`IPartyWriter` in the Contracts (PRD K5, K6).** Another module can create a person, a company or a membership through the Contracts, with exactly the rules, events and audit of the HTTP operations. A create is idempotent by an id the caller chooses: a repeat with an id that already exists returns the first record and changes nothing. It needs no new table and no migration. It is for the CRM's conversion of a lead; the calling module checks its own permission.

### Changed

- **Built on the kernel `0.2.0-alpha.13`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). The description (`openapi/parties.v1.json`) did not change.

## 0.2.0-alpha.9

**Upgrade from `0.2.0-alpha.8`:** this version needs the kernel `0.2.0-alpha.9` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.9` in `Directory.Packages.props`, then restore. **The module has a schema change:** add a migration to the application (`eolent migrations add WidenPersonNameKey`), see below.

**Schema change:** `Person.NameKey` is now `nvarchar(255)` / `varchar(255)` (was 200). Add a migration to the application (`eolent migrations add WidenPersonNameKey`); widening a column keeps every row and the `(tenant, nameKey)` index is rebuilt by the database, so it is safe on existing data.

### Fixed

- **A person with a long name could be refused or fail on the database.** The key used to find namesakes is both names joined by a space (up to 201 characters when each is 100), but its column and rule held 200. Now the key may have 255 characters (`PersonDraftValidator.NameKeyLength`), so any two valid names fit. The names themselves are still limited to 100 characters each. The OpenAPI description did not change.
- **The answers of a change to a person show their links.** `PATCH`, deactivate, reactivate and erase of a person answered an empty `companyIds`, so a client that replaced what it held with the answer lost them. They now carry `companyIds` and `linkedCompanyId` like `GET /people/{id}` (after an erase the link is null, the memberships stay). A newly created person has none yet. The description (`openapi/parties.v1.json`) did not change.
- **The Czech messages are complete:** `i18n/cs.json` had 13 of the 31 keys of `i18n/en.json`, so the other 18 answers (erased records, links to a person, the primary address, a membership's company, person, relationship name and manager, and the legacy identifiers) fell back to English. A test now requires the same keys and placeholders in both files.

### Changed

- **Built on the kernel `0.2.0-alpha.9`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024).
- **A change to an erased person or company is refused** with `Parties.Person.Erased` / `Parties.Company.Erased` (validation error on `status`), the same code reactivating them already answered. This covers `PATCH` of a person or a company and adding, changing or removing an address of an erased company. Before, such a request wrote new personal data onto the placeholder; erasure cannot be undone (PRD D3), and the Kotlin implementation already refused it.
- **The people list shows `companyIds` and `linkedCompanyId`** on every item, as a single person and a search already did (PRD P2, C4). The plain list used to answer an empty `companyIds` and a null `linkedCompanyId`; a search answered `companyIds` but no `linkedCompanyId`. The description (`openapi/parties.v1.json`) did not change. A page needs one query for the linked companies and one lookup of the memberships per person.

## 0.2.0-alpha.8

**Upgrade from `0.2.0-alpha.7`:** this version needs the kernel `0.2.0-alpha.8` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.8` in `Directory.Packages.props`, then restore. The module has no schema change.

### Changed

- **Built on the kernel `0.2.0-alpha.8`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). The module's code and its description (`openapi/parties.v1.json`) did not change.

### Security

- **The kernel `0.2.0-alpha.8` fixes the `Microsoft.Bcl.Cryptography` advisory** [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) in its own dependencies; the packages of this repository take it with the kernel.

## 0.2.0-alpha.7

**Upgrade from `0.2.0-alpha.6`:** this version needs the kernel `0.2.0-alpha.7` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.7` in `Directory.Packages.props`, then restore. The module has no schema change.

### Changed

- **Built on the kernel `0.2.0-alpha.7`** (`EolentKernelVersion`), one version for all of Eolent (hub ADR 0024). The module's code and its description (`openapi/parties.v1.json`) did not change.
- **New transitive packages** from the kernel `0.2.0-alpha.7`: `Cronos` 0.13.0 and `PublicHoliday` 4.0.2.

### Security

- **`Microsoft.Bcl.Cryptography` is held at 10.0.16** (was 10.0.2, transitive), which fixes the high severity vulnerability [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg). The packages now depend on it, so an application that installs `Eolent.Parties` gets 10.0.16.

## 0.2.0-alpha.6

**The version jumps from `0.2.0-alpha.2` to `0.2.0-alpha.6`:** from this release on, the whole of Eolent has one version (hub ADR 0024), so this module takes the version of the kernel it is released with. Versions `0.2.0-alpha.3` to `0.2.0-alpha.5` do not exist for it.

**Upgrade from `0.2.0-alpha.2`:** this version needs the kernel `0.2.0-alpha.6` or later in the `0.2` minor. Raise the kernel (`EolentVersion` in an application made with `dotnet new eolent-saas`) and `Eolent.Parties` to `0.2.0-alpha.6` in `Directory.Packages.props`, then restore.

### Changed

- **Built on the kernel `0.2.0-alpha.6`** (`EolentKernelVersion`). The module's code did not change.
- **Transitive packages at 11.0.0**, from the kernel `0.2.0-alpha.6`: `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.DependencyInjection.Abstractions` and `Microsoft.Extensions.Logging.Abstractions` (were 10.0.15), and the new `System.Diagnostics.DiagnosticSource`. An application that pins `Microsoft.Extensions.*` at 10.x in its `Directory.Packages.props` moves those pins to 11.0.0.

## 0.2.0-alpha.2

**Upgrade from `0.2.0-alpha.1`:** this version needs the kernel `0.2.0-alpha.2` or later in the `0.2` minor. Raise `EolentVersion` to `0.2.0-alpha.2` (if it is lower) and `Eolent.Parties` to `0.2.0-alpha.2` in `Directory.Packages.props`, then restore. There is no schema change, and no endpoint changed; a client generated from the description may now send a partial `application/json` PATCH body.

### Added

- **The OpenAPI description of the module as a golden file**, `openapi/parties.v1.json`: `OpenApiTests` serves the description of a host with Parties only (the kernel's `MapEolentOpenApi`, which also checks the manifest's operations) and fails when it differs from the file. The React implementation, eolent-parties-react, generates its types from it. After changing an endpoint run the tests with `EOLENT_UPDATE_OPENAPI=1` and commit the file. The description is the one `0.2.0-alpha.1` serves; no endpoint changed. Its paths and schemas are the Parties part of the kernel's `erp.v1.json` at `0.2.0-alpha.1`, unchanged. Its `info.version` (`1.0.0`) is the version of the `v1` API, not of the package.

### Changed

- **Built on the kernel `0.2.0-alpha.2`** (`EolentKernelVersion`). Its OpenAPI generation no longer lists required properties in any body of a PATCH, because a PATCH reads every content type it accepts as a JSON Merge Patch: `openapi/parties.v1.json` loses the `required` lists of the five `application/json` PATCH bodies, so a client generated from it may send a partial body with either content type. No endpoint changed. The kernel's release also pins old transitive packages to supported versions, which changes the lock files.

## 0.2.0-alpha.1 (the first release from this repository)

The Parties module leaves the kernel repository and becomes an add-on with a repository of its own (hub [ADR 0013](https://github.com/eolent/eolent/blob/main/docs/adr/0013-add-on-modules.md)). The package ids do not change: `0.1.0-alpha.1` was published from [eolent-dotnet](https://github.com/eolent/eolent-dotnet), with the kernel, and this is the next version. The history of the module's code came along (`git filter-repo`), so `git log` and `git blame` go back to its first commit. The module itself, its manifest and its HTTP contract are unchanged since `0.1.0-alpha.1`.

**Upgrade from `0.1.0-alpha.1`:** this version needs the `0.2` kernel. Move the kernel and Parties together, in one change: `EolentVersion` to `0.2.0-alpha.1` and `Eolent.Parties` to `0.2.0-alpha.1` in `Directory.Packages.props`, then restore. There is no schema change. An application that stays on the `0.1` kernel keeps Parties at `0.1.0-alpha.1`.

### Added

- The repository: CI (build, the module's tests, the architecture rules through the published `Eolent.Architecture` package, the data contract on a real PostgreSQL and SQL Server through the kernel's test packages, packages, licences, every PRD requirement has a test), the release workflow, and a nightly build against the kernel's `main` branch.
