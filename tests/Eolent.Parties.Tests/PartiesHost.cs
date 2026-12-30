using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Audit.Api;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Settings;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Eolent.Parties.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eolent.Parties.Tests;

/// <summary>
/// The Parties module in a real pipeline (tenancy, authentication, permissions, errors, ETags, idempotency, the data layer on the in-memory provider): what the endpoints do over HTTP. The in-memory provider
/// enforces no unique index, so the rules the database enforces are tested on PostgreSQL and SQL Server in the data contract.
/// </summary>
public sealed class PartiesHost : IAsyncDisposable
{
    public static readonly Guid Admin = Guid.Parse("a0000000-0000-4000-8000-0000000000aa");

    public static readonly Guid Reader = Guid.Parse("a0000000-0000-4000-8000-0000000000bb");

    public static readonly Guid CompanyClerk = Guid.Parse("a0000000-0000-4000-8000-0000000000dd");

    public static readonly Guid Operator = Guid.Parse("c0000000-0000-4000-8000-0000000000cc");

    /// <summary>May create and import companies, and may not read people.</summary>
    public static readonly Guid CompanyImporter = Guid.Parse("a0000000-0000-4000-8000-0000000000ee");

    /// <summary>May create and import people, and may not confirm namesakes.</summary>
    public static readonly Guid PeopleImporter = Guid.Parse("a0000000-0000-4000-8000-0000000000ff");

    private readonly WebApplication _app;
    private readonly TestTokenIssuer _issuer = new();

    private sealed class Context(DbContextOptions<Context> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
        : EolentDbContext(options, tenant, catalog, models);

    private sealed class Tenants : ITenantDirectory
    {
        private static readonly TenantInfo[] All = [new(ConformanceFixture.TenantA, "alpha", TenantStatus.Active), new(ConformanceFixture.TenantB, "beta", TenantStatus.Active)];

        public Task<TenantInfo?> FindByIdAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Id == id));

        public Task<TenantInfo?> FindBySlugAsync(string slug, CancellationToken cancellationToken) => Task.FromResult(All.FirstOrDefault(t => t.Slug == slug));
    }

    /// <summary>The module on the in-memory provider, or on the real database that <paramref name="provider"/> configures (an empty one: its schema is created).</summary>
    public PartiesHost(bool audit = false, Action<DbContextOptionsBuilder>? provider = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new Capture(Errors));
        builder.Configuration["Parties:TombstoneSecret"] = "test-secret-of-the-installation";
        builder.Services.AddEolent(modules =>
        {
            modules.AddModule(new PartiesModule());
            if (audit)
            {
                modules.AddModule(new AuditModule());
            }
        });
        if (audit)
        {
            builder.Services.AddEolentAudit();
        }

        builder.Services.AddEolentTenancy();
        builder.Services.AddSingleton<ITenantDirectory, Tenants>();
        builder.Services.AddEolentAuthorization(options => options.HostPrincipalsMayHoldTenantPermissions = true);
        var grants = new InMemoryGrantStore();
        grants.Set(Admin, ConformanceFixture.TenantA, true);
        grants.Set(Reader, ConformanceFixture.TenantA, false, "Parties.Companies", "Parties.Companies.Read", "Parties.People", "Parties.People.Read");
        grants.Set(CompanyClerk, ConformanceFixture.TenantA, false, "Parties.Companies", "Parties.Companies.Read", "Parties.Companies.Create", "Parties.Companies.Update");
        grants.Set(ConformanceFixture.UserB.Subject, ConformanceFixture.TenantB, true);
        grants.Set(CompanyImporter, ConformanceFixture.TenantA, false, "Parties.Companies", "Parties.Companies.Read", "Parties.Companies.Create", "Parties.Companies.Import");
        grants.Set(PeopleImporter, ConformanceFixture.TenantA, false, "Parties.People", "Parties.People.Read", "Parties.People.Create", "Parties.People.Import");
        grants.Set(Operator, null, false, "Parties.Migration", "Parties.Migration.Resolve");
        builder.Services.AddSingleton<IGrantStore>(grants);
        builder.Services.AddSingleton<IFeatureOverrideStore, InMemoryFeatureOverrideStore>();
        builder.Services.AddSingleton<ISettingStore, InMemorySettingStore>();
        builder.Services.AddEolentSettings();
        builder.Services.AddEolentListQueries();
        var database = Guid.NewGuid().ToString();
        builder.Services.AddEolentData<Context>((_, options) =>
        {
            if (provider is null)
            {
                options.UseInMemoryDatabase(database);
            }
            else
            {
                provider(options);
            }
        });
        builder.Services.AddEolentOutbox();
        builder.Services.AddEolentTestAuthentication(_issuer);
        _app = builder.Build();
        _app.UseEolentProblemDetails();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseEolentAuthenticationCheck();
        _app.UseEolentTenancy();
        _app.UseEolentAuthorization();
        _app.MapEolentParties();
        // The OpenAPI description of the module alone; OpenApiTests keeps it as the golden file openapi/parties.v1.json, from which eolent-parties-react generates its types.
        _app.MapEolentOpenApi(options => options.Title = "Eolent Parties");
        if (provider is not null)
        {
            using var scope = _app.Services.CreateScope();
            using var tenant = AmbientTenantContext.Use(ConformanceFixture.TenantA);
            scope.ServiceProvider.GetRequiredService<EolentDbContext>().Database.EnsureCreated();
        }

        _app.StartAsync().GetAwaiter().GetResult();
    }

    public List<string> Errors { get; } = [];

    public IServiceProvider Services => _app.Services;

    private sealed class Capture(List<string> errors) : Microsoft.Extensions.Logging.ILoggerProvider
    {
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Sink(errors);

        public void Dispose()
        {
        }

        private sealed class Sink(List<string> errors) : Microsoft.Extensions.Logging.ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => logLevel >= Microsoft.Extensions.Logging.LogLevel.Error;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => errors.Add(exception?.ToString() ?? formatter(state, exception));
        }
    }

    public HttpClient Client(Guid subject, Guid? tenant = null)
    {
        var client = _app.GetTestClient();
        var principal = new TestPrincipal("test", subject, tenant ?? (subject == Operator ? null : ConformanceFixture.TenantA));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.Issue(principal));
        return client;
    }

    public static StringContent Json(object body, string contentType = "application/json") => new(JsonSerializer.Serialize(body), Encoding.UTF8, contentType);

    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _issuer.Dispose();
    }
}
