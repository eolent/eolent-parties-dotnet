using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using Eolent.Kernel.Data.PostgreSql;
using Eolent.Kernel.Data.SqlServer;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing.Data.PostgreSql;
using Eolent.Kernel.Testing.Data.SqlServer;
using Eolent.Parties.DataContract;
using Eolent.Parties.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Eolent.Parties.Tests;

// The data contract of the module (tests/Shared/PartiesContract) on each tier 1 database, through the kernel's test packages: one server in Docker per run, a database per test whose schema
// is built from the module's model. Every class here carries the trait Category=Database, so the build job leaves them out, and the trait Database=<name>, which the data jobs select by.

/// <summary>The context that builds the schema of a test database: the kernel's context with the Parties model only. The application owns the migrations; the tests build the schema from the model.</summary>
public sealed class SchemaContext(DbContextOptions<SchemaContext> options, IEnumerable<IModuleModel> models)
    : EolentDbContext(options, new AmbientTenantContext(), null, models);

/// <summary>One PostgreSQL server for all tests of the collection.</summary>
public sealed class PostgreSqlFixture : IAsyncLifetime, IAsyncDisposable
{
    private readonly PostgreSqlTestServer _server = new();

    public Task InitializeAsync() => _server.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _server.DisposeAsync();

    /// <summary>The connection string of a new database with nothing in it.</summary>
    public string EmptyConnectionString() => _server.EmptyDatabase(Guid.NewGuid().ToString("N"));

    /// <summary>The connection string of the database for <paramref name="name"/>; the database and the schema of the model are created on first use.</summary>
    public string ConnectionString(string name) => _server.Database(name, static connectionString =>
    {
        var builder = new DbContextOptionsBuilder<SchemaContext>();
        builder.UseEolentPostgreSql(connectionString);
        using var context = new SchemaContext(builder.Options, [new PartiesModel()]);
        context.Database.EnsureCreated();
    });
}

/// <summary>
/// One SQL Server for all tests of the collection. It runs the Developer edition of the Microsoft image with <c>ACCEPT_EULA=Y</c>: running these tests accepts Microsoft's licence terms for that
/// image, on the machine or CI runner that runs them.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime, IAsyncDisposable
{
    private readonly SqlServerTestServer _server = new();

    public Task InitializeAsync() => _server.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    ValueTask IAsyncDisposable.DisposeAsync() => _server.DisposeAsync();

    /// <summary>The connection string of a new database with nothing in it.</summary>
    public string EmptyConnectionString() => _server.EmptyDatabase(Guid.NewGuid().ToString("N"));

    /// <summary>The connection string of the database for <paramref name="name"/>; the database and the schema of the model are created on first use.</summary>
    public string ConnectionString(string name) => _server.Database(name, static connectionString =>
    {
        var builder = new DbContextOptionsBuilder<SchemaContext>();
        builder.UseEolentSqlServer(connectionString);
        using var context = new SchemaContext(builder.Options, [new PartiesModel()]);
        context.Database.EnsureCreated();
    });
}

[CollectionDefinition("postgresql")]
public sealed class PostgreSqlTestGroup : ICollectionFixture<PostgreSqlFixture>
{
}

[CollectionDefinition("sqlserver")]
public sealed class SqlServerTestGroup : ICollectionFixture<SqlServerFixture>
{
}

/// <summary>What the database enforces for the Parties module on a real PostgreSQL: unique numbers, the one primary address, search.</summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
[Trait("Database", "postgresql")]
public sealed class PostgreSqlPartiesTests(PostgreSqlFixture fixture) : PartiesDataContract
{
    protected override void UseProvider(DbContextOptionsBuilder builder, string database) => builder.UseEolentPostgreSql(fixture.ConnectionString(database));
}

/// <summary>What the database enforces for the Parties module on a real SQL Server: unique numbers, the one primary address, search.</summary>
[Collection("sqlserver")]
[Trait("Category", "Database")]
[Trait("Database", "sqlserver")]
public sealed class SqlServerPartiesTests(SqlServerFixture fixture) : PartiesDataContract
{
    protected override void UseProvider(DbContextOptionsBuilder builder, string database) => builder.UseEolentSqlServer(fixture.ConnectionString(database));
}

/// <summary>The import of companies and people on a real PostgreSql: it needs transactions and savepoints, which the in-memory provider has not.</summary>
[Collection("postgresql")]
[Trait("Category", "Database")]
[Trait("Database", "postgresql")]
public sealed class PostgreSqlImportTests(PostgreSqlFixture fixture) : ImportContract
{
    protected override Action<DbContextOptionsBuilder> Database()
    {
        var connectionString = fixture.EmptyConnectionString();
        return builder => builder.UseEolentPostgreSql(connectionString);
    }
}

/// <summary>The import of companies and people on a real SqlServer: it needs transactions and savepoints, which the in-memory provider has not.</summary>
[Collection("sqlserver")]
[Trait("Category", "Database")]
[Trait("Database", "sqlserver")]
public sealed class SqlServerImportTests(SqlServerFixture fixture) : ImportContract
{
    protected override Action<DbContextOptionsBuilder> Database()
    {
        var connectionString = fixture.EmptyConnectionString();
        return builder => builder.UseEolentSqlServer(connectionString);
    }
}
