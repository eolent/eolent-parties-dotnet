# Eolent.Parties

The **Parties** add-on module of [Eolent](https://github.com/eolent/eolent): companies (legal entities and people acting as one), their addresses and registration numbers, people, memberships (who works where) and the names of relationships. Other modules point at a company or a person by id and read it through the lookups of `Eolent.Parties.Contracts` (hub ADR 0009); Invoicing is the first module that does.

It is an add-on, not part of the kernel: it lives in its own repository, has the version of the kernel it is released with, and is built on the released kernel packages (`Eolent.Kernel*`, from [eolent-dotnet](https://github.com/eolent/eolent-dotnet)), exactly as a module of your own application would be (hub ADR 0013).

## Use it in an application

In an application made with `dotnet new eolent-saas` (or `eolent new`), at the same minor version as the kernel the application uses:

```xml
<!-- Directory.Packages.props -->
<PackageVersion Include="Eolent.Parties" Version="0.2.0-alpha.20" />

<!-- the host project -->
<PackageReference Include="Eolent.Parties" />
```

Then, in the host:

```csharp
using Eolent.Parties.Api;

modules.AddModule(new PartiesModule());    // next to the other modules, inside AddEolent
app.MapEolentParties();                     // next to the other Map calls
```

The module registers its own model, and the application's context takes it from the container (`IEnumerable<IModuleModel>`, as the `HostContext` of `dotnet new eolent-app` does), so there is nothing to pass by hand. A host made from the template already calls `AddEolentListQueries()`, which the list operations need for their cursors; add it to a host that is not. Add a migration (`eolent migrations add AddParties`): the module ships no migrations, the application owns them. When you upgrade a version that changes the data, the [changelog](CHANGELOG.md) names the data steps (`PartiesUpgrade.Statements`) that go into the migration. Set the installation secret of the legacy-key hashes, `Parties:TombstoneSecret` (for example `Parties__TombstoneSecret` in the environment): it has no default, and without it erasing a record that has a legacy id fails. The settings of the module, its permissions and operations are in its manifest, [`module.json`](src/Eolent.Parties/Eolent.Parties.Api/module.json).

| Version of `Eolent.Parties` | Kernel (`Eolent.Kernel*`) |
|---|---|
| `0.2.0-alpha.20` | `>=0.2.0-alpha.20 <0.3.0` |
| `0.2.0-alpha.19` | `>=0.2.0-alpha.19 <0.3.0` |
| `0.2.0-alpha.18` | `>=0.2.0-alpha.18 <0.3.0` |
| `0.2.0-alpha.17` | `>=0.2.0-alpha.17 <0.3.0` |
| `0.2.0-alpha.15` | `>=0.2.0-alpha.15 <0.3.0` |
| `0.2.0-alpha.14` | `>=0.2.0-alpha.14 <0.3.0` |
| `0.2.0-alpha.13` | `>=0.2.0-alpha.13 <0.3.0` |
| `0.2.0-alpha.9` | `>=0.2.0-alpha.9 <0.3.0` |
| `0.2.0-alpha.8` | `>=0.2.0-alpha.8 <0.3.0` |
| `0.2.0-alpha.7` | `>=0.2.0-alpha.7 <0.3.0` |
| `0.2.0-alpha.6` | `>=0.2.0-alpha.6 <0.3.0` |
| `0.2.0-alpha.2` | `>=0.2.0-alpha.2 <0.3.0` |
| `0.2.0-alpha.1` | `>=0.2.0-alpha.1 <0.3.0` |
| `0.1.0-alpha.1` | `0.1.0-alpha.1`, `0.1.0-alpha.2` (published from eolent-dotnet, before the split) |

## Packages

| Package | Holds |
|---|---|
| `Eolent.Parties` | the module: references the layers below; an application installs this one |
| `Eolent.Parties.Contracts` | what other modules may use: the lookups and the events. A module that depends on Parties references only this |
| `Eolent.Parties.Domain`, `.Application`, `.Infrastructure`, `.Api` | the layers (hub ADR 0004) |
| `Eolent.Parties.Load` | the writers that load an old system's records (hub `spec/load.md`); a load program references it, a web host does not |

## The contract

The specification of the module is in the hub: the PRD [`docs/prd/parties.md`](https://github.com/eolent/eolent/blob/main/docs/prd/parties.md) and the ERD [`docs/erd/parties.md`](https://github.com/eolent/eolent/blob/main/docs/erd/parties.md). They come first and the code follows them; every requirement has a test that names it.

## Work on it

```bash
dotnet build                                          # warnings are errors
dotnet test --filter "Category!=Database"             # the module's tests and the architecture rules
dotnet test --filter "Database=postgresql"            # the data contract on a real PostgreSQL (Docker)
dotnet test --filter "Database=sqlserver"             # and on SQL Server (Docker; accepts Microsoft's image licence)
```

See [`AGENTS.md`](AGENTS.md) for the repository and [`src/Eolent.Parties/AGENTS.md`](src/Eolent.Parties/AGENTS.md) for the module. Licence: Apache-2.0.
