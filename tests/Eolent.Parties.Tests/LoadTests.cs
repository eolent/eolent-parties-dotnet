using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Data.SqlServer;
using Eolent.Kernel.Load;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Tenants;
using Eolent.Parties.Api;
using Eolent.Parties.Application;
using Eolent.Parties.Domain;
using Eolent.Parties.Load;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Eolent.Parties.Tests;

/// <summary>The load of an old system into the module (hub spec/load.md), on each database.</summary>
public abstract class LoadContract : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly LoadKey Key = LoadKey.FromBase64("ZW9sZW50LWNvbmZvcm1hbmNlLWxvYWQta2V5LTAwMDE=");

    private const string Mapping = """
        { "mappingVersion": "1", "source": "old", "timeZone": "Europe/Prague",
          "entities": [
            { "target": "Parties.Company", "from": "firms", "key": ["id"],
              "fields": {
                "name": { "column": "name" }, "kind": { "column": "kind" }, "registrationNumber": { "column": "reg" }, "taxNumber": { "column": "vat" }, "country": { "column": "country" },
                "email": { "column": "email" }, "addressLine1": { "column": "street" }, "addressCity": { "column": "city" }, "addressCountry": { "column": "country" },
                "tradeName": { "column": "trade" }, "taxRegime": { "column": "regime" }, "stateRegistration": { "column": "state" } } },
            { "target": "Parties.CompanyAddress", "from": "places", "key": ["id"],
              "fields": { "companyId": { "ref": "Parties.Company", "column": "firm" }, "line1": { "column": "street" }, "city": { "column": "city" }, "country": { "column": "country" } } },
            { "target": "Parties.Person", "from": "people", "key": ["id"],
              "fields": { "firstName": { "column": "first" }, "lastName": { "column": "last" }, "email": { "column": "email" } } },
            { "target": "Parties.RelationshipName", "from": "roles", "key": ["id"],
              "fields": { "code": { "column": "code" }, "text": { "column": "label" }, "language": { "column": "lang" } } },
            { "target": "Parties.Membership", "from": "jobs", "key": ["id"],
              "fields": {
                "companyId": { "ref": "Parties.Company", "column": "firm" }, "personId": { "ref": "Parties.Person", "column": "person" },
                "relationshipNameId": { "ref": "Parties.RelationshipName", "column": "role" }, "relationshipCode": { "column": "code" },
                "position": { "column": "position" }, "validFrom": { "column": "since" }, "validTo": { "column": "until" },
                "reportsToMembershipId": { "ref": "Parties.Membership", "column": "boss" } },
              "later": ["reportsToMembershipId"] }
          ] }
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("eolent-parties-load-").FullName;

    /// <summary>The connection string of a new, empty database.</summary>
    protected abstract string NewDatabase();

    protected abstract void UseProvider(DbContextOptionsBuilder builder, string connectionString);

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    private sealed class Context(DbContextOptions<Context> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
        : EolentDbContext(options, tenant, catalog, models);

    private async Task<ServiceProvider> HostAsync()
    {
        var connection = NewDatabase();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Parties:TombstoneSecret"] = "test-secret-of-the-installation" }).Build());
        services.AddSingleton<ICallerAccessor, AmbientCaller>();
        services.AddEolent(static modules => modules.AddModule(new PartiesModule()));
        services.AddEolentTenancy();
        services.AddEolentData<Context>((_, options) => UseProvider(options, connection));
        services.AddEolentOutbox();
        services.AddEolentLoad();
        services.AddPartiesLoadWriters();
        var host = services.BuildServiceProvider(validateScopes: true);
        using var tenant = AmbientTenantContext.Use(Tenant);
        await using var scope = host.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<Context>().Database.EnsureCreatedAsync();
        return host;
    }

    private void Write(string table, params object[] rows) => File.WriteAllText(Path.Combine(_folder, table + ".json"), JsonSerializer.Serialize(rows));

    private static object Firm(int id, string name, string? reg = null, string? vat = null, string? country = "CZ", string? email = null, string kind = "legalEntity", string? street = null, string? city = null, string? trade = null, string? regime = null, string? state = null)
        => new { id, name, kind, reg, vat, country, email, street, city, trade, regime, state };

    private static object Person(int id, string first, string last, string? email = null) => new { id, first, last, email };

    private static object Job(int id, int firm, int person, int? role = null, string? code = null, string since = "2020-01-01", string? until = null, int? boss = null, string? position = null)
        => new { id, firm, person, role, code, since, until, boss, position };

    private void WriteSample()
    {
        Write("firms",
            Firm(1, "Acme", "111", "CZ111", email: "office@acme.example", street: "Long 1", city: "Brno", trade: "Acme Tools", regime: "simplified", state: "SR-1"),
            Firm(2, "Acme written again", "222", "CZ 111", country: "SK"),
            Firm(3, "No country", "333", country: null),
            Firm(4, "Bad mail", email: "not an address"),
            Firm(5, "Same number", "111"),
            Firm(6, "", "666"));
        Write("places", new { id = 1, firm = 1, street = "Short 2", city = "Praha", country = "CZ" });
        Write("people", Person(1, "Jana", "Novak", "jana@example.com"), Person(2, "Jana", "Novak"), Person(3, "Petr", "Svoboda", "jana@example.com"), Person(4, "Eva", "Mala"));
        Write("roles", new { id = 1, code = "driver", label = "Driver", lang = "en" });
        Write("jobs",
            Job(1, 1, 1, role: 1, position: "Truck", boss: 2),
            Job(2, 1, 4, role: 1),
            Job(3, 1, 4, role: 1, since: "2021-01-01"),
            Job(4, 1, 1, code: "employee"),
            Job(5, 1, 1, code: "no-such-name"));
    }

    private Task<LoadResult> RunAsync(IServiceProvider host) => LoadRunner.RunAsync(host, new LoadRequest { Mapping = LoadMapping.Parse(Mapping), Source = new FolderLoadSource(_folder), TenantId = Tenant, Key = Key });

    private static async Task<T> InScopeAsync<T>(ServiceProvider host, Func<IServiceProvider, Task<T>> work)
    {
        using var tenant = AmbientTenantContext.Use(Tenant);
        await using var scope = host.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static Task<List<T>> AllAsync<T>(ServiceProvider host)
        where T : class
        => InScopeAsync(host, static services => services.GetRequiredService<Context>().Set<T>().AsNoTracking().ToListAsync());

    private static List<string> Lines(IEnumerable<(string Entity, string? LegacyId, string Code)> rows) => [.. rows.Select(static r => $"{r.Entity} {r.LegacyId} {r.Code}").Order(StringComparer.Ordinal)];

    [Fact]
    [Trait("requirement", "G1")]
    [Trait("requirement", "G4")]
    public async Task A_load_writes_what_can_be_stored_marks_the_doubtful_and_refuses_the_rest_and_a_second_run_changes_nothing()
    {
        await using var host = await HostAsync();
        WriteSample();

        var result = await RunAsync(host);

        Assert.Equal(
            [
                "Parties.Company old:firms:5 Parties.Company.RegistrationNumberExists",
                "Parties.Company old:firms:6 Eolent.Validation.Required",
                "Parties.Membership old:jobs:5 Parties.Membership.RelationshipNameNotFound",
                "Parties.Person old:people:3 Parties.Person.EmailExists",
            ],
            Lines(result.Rejected.Select(static r => (r.Entity, r.LegacyId, r.Code))));
        Assert.Equal(
            [
                "Parties.Company old:firms:2 Parties.Company.TaxNumberExists",
                "Parties.Company old:firms:3 Eolent.Validation.Required",
                "Parties.Company old:firms:4 Eolent.Validation.Invalid",
                "Parties.Membership old:jobs:3 Parties.Membership.Overlaps",
                "Parties.Person old:people:2 Parties.Person.NameExists",
            ],
            Lines(result.Marked.Select(static m => (m.Entity, (string?)m.LegacyId, m.Code))));

        var companies = (await AllAsync<Company>(host)).ToDictionary(static c => c.LegacyId!);
        Assert.Equal(4, companies.Count);
        Assert.Equal(("Acme Tools", "simplified", "SR-1"), (companies["old:firms:1"].TradeName, companies["old:firms:1"].TaxRegime, companies["old:firms:1"].StateRegistration));
        Assert.Equal(("CZ111", (string?)null), (companies["old:firms:2"].TaxKey, companies["old:firms:2"].TaxClaim));
        Assert.Equal("not an address", companies["old:firms:4"].Email);
        var addresses = await AllAsync<CompanyAddress>(host);
        Assert.Equal([("Long 1", true), ("Short 2", false)], addresses.OrderBy(static a => a.Line1).Select(static a => (a.Line1, a.IsPrimary)));
        var jobs = (await AllAsync<Membership>(host)).ToDictionary(static m => m.LegacyId!);
        Assert.Equal(4, jobs.Count);
        Assert.Equal(jobs["old:jobs:2"].Id, jobs["old:jobs:1"].ReportsToMembershipId);
        Assert.Equal("Truck", jobs["old:jobs:1"].Position);

        // Nothing leaves the process.
        Assert.Empty(await InScopeAsync(host, static services => services.GetRequiredService<Context>().Outbox.AsNoTracking().ToListAsync()));

        var second = await RunAsync(host);

        Assert.All(second.Entries, static e => Assert.Equal((0, 0), (e.Created, e.Updated)));
        Assert.Equal(4, (await AllAsync<Company>(host)).Count);
        Assert.Equal(2, (await AllAsync<CompanyAddress>(host)).Count);
        Assert.Equal(3, (await AllAsync<Person>(host)).Count);
        Assert.Equal(4, (await AllAsync<Membership>(host)).Count);
    }

    [Fact]
    [Trait("requirement", "G1")]
    [Trait("requirement", "G5")]
    public async Task A_changed_old_row_changes_the_record_and_an_erased_one_never_comes_back()
    {
        await using var host = await HostAsync();
        Write("firms", Firm(1, "Acme", "111"));
        Write("places");
        Write("people", Person(1, "Jana", "Novak"), Person(2, "Petr", "Svoboda"));
        Write("roles");
        Write("jobs");
        await RunAsync(host);
        // Erased before the first load, as an application that had already imported it would have left it.
        await InScopeAsync(host, static async services =>
        {
            await services.GetRequiredService<IErasureStore>().AddTombstoneAsync(
                LegacyEntityTypes.Company, services.GetRequiredService<ILegacyKeyHasher>().Hash(LegacyEntityTypes.Company, "old:firms:9"), DateTimeOffset.UtcNow, CancellationToken.None);
            await services.GetRequiredService<Kernel.Persistence.IUnitOfWork>().CommitAsync(CancellationToken.None);
            return 0;
        });
        await InScopeAsync(host, static async services =>
        {
            var db = services.GetRequiredService<Context>();
            var id = await db.Set<Person>().Where(static p => p.LastName == "Novak").Select(static p => p.Id).SingleAsync();
            var person = await services.GetRequiredService<IPersonStore>().GetAsync(id, CancellationToken.None);
            await services.GetRequiredService<ErasureService>().ErasePersonAsync(person!, CancellationToken.None);
            return 0;
        });

        Write("firms", Firm(1, "Acme renamed", "111"), Firm(9, "Forgotten"));
        var result = await RunAsync(host);

        Assert.Equal(["Parties.Company old:firms:9 Parties.Legacy.Erased"], Lines(result.Rejected.Select(static r => (r.Entity, r.LegacyId, r.Code))));
        Assert.Equal("Acme renamed", Assert.Single(await AllAsync<Company>(host)).Name);
        var people = await AllAsync<Person>(host);
        Assert.Equal(2, people.Count);
        Assert.DoesNotContain(people, static p => p.FirstName == "Jana");
        Assert.Equal(1, result.Entries.Single(static e => e.Entity == "Parties.Person").Erased);
    }

    [Fact]
    [Trait("requirement", "G1")]
    public async Task A_plan_names_the_values_that_are_one_once_they_are_stored()
    {
        await using var host = await HostAsync();
        Write("firms",
            Firm(1, "Acme", "12 34", "CZ-555"),
            Firm(2, "Acme again", "1234", "cz 555"),
            Firm(3, "Dash", "-", "."),
            Firm(4, "Dot", ".", "-"),
            Firm(5, "Abroad", "1234", "CZ555", country: "SK"));
        Write("places");
        Write("people", Person(1, "Jana", "Novak", "Jana@Example.com"), Person(2, "Eva", "Mala", " jana@example.com"));
        Write("roles", new { id = 1, code = "driver", label = "Driver", lang = "en" }, new { id = 2, code = "driver ", label = "Driver too", lang = "en" });
        Write("jobs");

        var plan = await LoadRunner.PlanAsync(host, new LoadPlanRequest { Mapping = LoadMapping.Parse(Mapping), Source = new FolderLoadSource(_folder), TenantId = Tenant });

        Assert.Equal(
            ["code old:roles:1 old:roles:2", "country+registrationNumber old:firms:1 old:firms:2", "country+taxNumber old:firms:1 old:firms:2", "email old:people:1 old:people:2"],
            plan.Repeated.Select(static r => $"{string.Join('+', r.Fields)} {string.Join(' ', r.LegacyIds)}").Order(StringComparer.Ordinal));
        var result = await RunAsync(host);
        Assert.Equal(["old:firms:2", "old:people:2", "old:roles:2"], result.Rejected.Select(static r => r.LegacyId).Order(StringComparer.Ordinal));
        // The plan says the code that the run gives.
        Assert.Equal(result.Rejected.Where(static r => r.Entity != "Parties.Company").Select(static r => r.Code).Order(StringComparer.Ordinal), plan.Repeated.Where(static r => r.Entity != "Parties.Company").Select(static r => r.Code).Order(StringComparer.Ordinal));
        Assert.Equal(1, plan.Entries.Single(static e => e.Entity == "Parties.Company").Rejected);
    }

    [Fact]
    public async Task The_loading_operations_refuse_to_run_outside_a_load()
    {
        await using var host = await HostAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => InScopeAsync(host, static services =>
            services.GetRequiredService<PartiesLoading>().CreatePersonAsync(new LoadPerson("Jana", "Novak"), "old:people:1", static (_, _) => { }, CancellationToken.None)));
    }
}

[Trait("Category", "Database")]
[Trait("Database", "postgresql")]
[Collection("postgresql")]
public sealed class PostgreSqlLoadTests(PostgreSqlFixture server) : LoadContract
{
    protected override string NewDatabase() => server.EmptyConnectionString();

    protected override void UseProvider(DbContextOptionsBuilder builder, string connectionString) => builder.UseEolentPostgreSql(connectionString);
}

[Trait("Category", "Database")]
[Trait("Database", "sqlserver")]
[Collection("sqlserver")]
public sealed class SqlServerLoadTests(SqlServerFixture server) : LoadContract
{
    protected override string NewDatabase() => server.EmptyConnectionString();

    protected override void UseProvider(DbContextOptionsBuilder builder, string connectionString) => builder.UseEolentSqlServer(connectionString);
}
