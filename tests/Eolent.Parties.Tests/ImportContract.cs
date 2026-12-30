using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Eolent.Parties.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Eolent.Parties.Tests;

/// <summary>The import of companies and people (hub spec/import.md) over HTTP, on each database.</summary>
public abstract class ImportContract
{
    private const string Companies = "/api/v1/companies/actions/import";
    private const string People = "/api/v1/people/actions/import";

    /// <summary>The provider of a new, empty database.</summary>
    protected abstract Action<DbContextOptionsBuilder> Database();

    private PartiesHost Host() => new(audit: true, Database());

    [Fact]
    [Trait("requirement", "IM1")]
    [Trait("requirement", "C1")]
    [Trait("requirement", "C3")]
    public async Task A_check_of_companies_writes_nothing_and_the_import_creates_them_with_the_entries_of_a_create_and_one_of_the_import()
    {
        await using var host = Host();
        var rows = new object[]
        {
            new { name = "Acme", kind = "legalEntity", registrationNumber = "123 45 678", taxNumber = "CZ12345678", country = "cz" },
            new { name = "Bare", kind = "legalEntity" },
        };

        var check = await ImportAsync(host, PartiesHost.Admin, Companies, true, rows);

        Assert.Equal((2, 0, 0), (Int(check, "wouldCreate"), Int(check, "skipped"), check.GetProperty("errors").GetArrayLength()));
        Assert.Equal(0, await CountAsync<Company>(host));
        Assert.Empty(await OutboxAsync(host));

        var created = await ImportAsync(host, PartiesHost.Admin, Companies, false, rows);

        Assert.Equal((2, 0), (Int(created, "created"), Int(created, "skipped")));
        Assert.Equal(2, await CountAsync<Company>(host));
        var outbox = await OutboxAsync(host);
        Assert.Equal(2, outbox.Count(static t => t == "parties.company.created"));
        Assert.Equal(2, outbox.Count(static t => t == "create Parties.Company"));
        Assert.Single(outbox, "action:import Parties.Company");

        // The same rows again: the one with a registration number is there; a row without one has no key and is created again.
        var again = await ImportAsync(host, PartiesHost.Admin, Companies, false, rows);
        Assert.Equal((1, 1), (Int(again, "created"), Int(again, "skipped")));
    }

    [Fact]
    [Trait("requirement", "IM1")]
    [Trait("requirement", "C3")]
    [Trait("requirement", "C6")]
    public async Task A_tax_number_is_taken_once_with_or_without_its_prefix_also_between_two_rows_of_one_request()
    {
        await using var host = Host();
        await ImportAsync(host, PartiesHost.Admin, Companies, false, new { name = "First", kind = "legalEntity", taxNumber = "CZ11111111", country = "CZ" });

        foreach (var dryRun in new[] { true, false })
        {
            var answer = await ImportAsync(host, PartiesHost.Admin, Companies, dryRun,
                new { name = "Stored clash", kind = "legalEntity", taxNumber = "11111111", country = "CZ" },
                new { name = "One", kind = "legalEntity", taxNumber = "22222222", country = "CZ" },
                new { name = "Two", kind = "legalEntity", taxNumber = "CZ22222222", country = "CZ" },
                new { name = "Same key", kind = "legalEntity", registrationNumber = "777", country = "CZ" },
                new { name = "Same key too", kind = "legalEntity", registrationNumber = "7 7 7", country = "cz" });

            Assert.Equal(
                [
                    (1, "taxNumber", "Parties.Company.TaxNumberExists"),
                    (3, "taxNumber", "Parties.Company.TaxNumberExists"),
                    (4, "registrationNumber", "Eolent.Validation.Duplicate"),
                    (5, "registrationNumber", "Eolent.Validation.Duplicate"),
                ],
                Errors(answer));
            Assert.Equal(1, await CountAsync<Company>(host));
        }
    }

    [Fact]
    [Trait("requirement", "IM1")]
    [Trait("requirement", "C7")]
    public async Task A_row_names_the_person_of_a_company_by_email_and_linking_needs_the_permission_to_read_people()
    {
        await using var host = Host();
        await ImportAsync(host, PartiesHost.Admin, People, false, new { firstName = "Eva", lastName = "Sample", email = "eva@example.com" });
        var row = new { name = "Eva Sample", kind = "naturalPerson", person = " EVA@example.com " };

        // Without Parties.People.Read nobody is matched, known or not, and an id is refused as in a create.
        Guid id;
        using (var scope = host.Services.CreateScope())
        using (AmbientTenantContext.Use(ConformanceFixture.TenantA))
        {
            id = await scope.ServiceProvider.GetRequiredService<EolentDbContext>().Set<Person>().Select(static p => p.Id).SingleAsync();
        }

        var hidden = await ImportAsync(host, PartiesHost.CompanyImporter, Companies, false, row,
            new { name = "Nobody", kind = "naturalPerson", person = "nobody@example.com" });
        Assert.Equal([(1, "person", "Eolent.Validation.UnknownValue"), (2, "person", "Eolent.Validation.UnknownValue")], Errors(hidden));
        var byId = await ImportAsync(host, PartiesHost.CompanyImporter, Companies, false, new { name = "Eva Sample", kind = "naturalPerson", personId = id });
        Assert.Equal([(1, null, "Eolent.Forbidden")], Errors(byId));

        var linked = await ImportAsync(host, PartiesHost.Admin, Companies, false, row);
        Assert.Equal(1, Int(linked, "created"));
        var twice = await ImportAsync(host, PartiesHost.Admin, Companies, false, new { name = "Another", kind = "naturalPerson", person = "eva@example.com" });
        Assert.Equal([(1, "person", "Parties.Company.PersonAlreadyLinked")], Errors(twice));
    }

    [Fact]
    [Trait("requirement", "IM1")]
    [Trait("requirement", "P1")]
    [Trait("requirement", "P3")]
    public async Task People_are_skipped_by_email_and_a_namesake_needs_the_confirmation_that_a_create_needs()
    {
        await using var host = Host();
        var rows = new object[]
        {
            new { firstName = "Jan", lastName = "Sample", email = "jan@example.com", phone = "+420 111 222 333" },
            new { firstName = "Petra", lastName = "Example" },
        };

        Assert.Equal(2, Int(await ImportAsync(host, PartiesHost.PeopleImporter, People, true, rows), "wouldCreate"));
        Assert.Equal(0, await CountAsync<Person>(host));
        Assert.Empty(await OutboxAsync(host));
        Assert.Equal(2, Int(await ImportAsync(host, PartiesHost.PeopleImporter, People, false, rows), "created"));

        // The row with an e-mail is there; the one without has no key and its name is taken.
        var again = await ImportAsync(host, PartiesHost.PeopleImporter, People, false, rows);
        Assert.Equal((0, 1), (Int(again, "created"), Int(again, "skipped")));
        Assert.Equal([(2, "lastName", "Parties.Person.NameExists")], Errors(again));

        var unconfirmed = await ImportAsync(host, PartiesHost.PeopleImporter, People, false, new { firstName = "Petra", lastName = "Example", confirmDistinct = true });
        Assert.Single(Errors(unconfirmed));
        var confirmed = await ImportAsync(host, PartiesHost.Admin, People, false, new { firstName = "Petra", lastName = "Example", confirmDistinct = true });
        Assert.Equal(1, Int(confirmed, "created"));
        Assert.Equal(3, await CountAsync<Person>(host));
    }

    [Fact]
    [Trait("requirement", "IM1")]
    [Trait("requirement", "P1")]
    public async Task A_refused_row_and_the_log_repeat_nothing_of_the_person()
    {
        await using var host = Host();
        await ImportAsync(host, PartiesHost.Admin, People, false, new { firstName = "Zdislava", lastName = "Secretive", email = "zdislava@example.com" });

        var client = host.Client(PartiesHost.Admin);
        var response = await client.PostAsync(People, PartiesHost.Json(new
        {
            dryRun = false,
            rows = new object[]
            {
                new { firstName = "Zdislava", lastName = "Secretive", phone = "+420 999 888 777" },
                new { firstName = "Twin", lastName = "Onlyonce", email = "twin@example.com" },
                new { firstName = "Twinned", lastName = "Onlyonce", email = "TWIN@example.com" },
                new { firstName = "Quido", lastName = "Wrongmail", email = "quido.example.com", note = 5 },
                new { firstName = "Quirin", lastName = "Wrongaddress", email = "quirin.example.com" },
            },
        }));

        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5, JsonDocument.Parse(text).RootElement.GetProperty("errors").GetArrayLength());
        foreach (var value in new[] { "Zdislava", "Secretive", "999", "twin@", "Onlyonce", "Quido", "quido", "Quirin", "quirin" })
        {
            Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(host.Errors, e => e.Contains(value, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    [Trait("requirement", "IM1")]
    [Trait("requirement", "X1")]
    public async Task An_import_needs_its_permission_and_the_permission_of_the_create()
    {
        await using var host = Host();
        var row = new { name = "Acme", kind = "legalEntity" };

        // The clerk may create companies and not import them; the people importer neither.
        foreach (var subject in new[] { PartiesHost.CompanyClerk, PartiesHost.Reader, PartiesHost.PeopleImporter })
        {
            var response = await host.Client(subject).PostAsync(Companies, PartiesHost.Json(new { dryRun = true, rows = new object[] { row } }));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        var refused = await host.Client(PartiesHost.CompanyImporter).PostAsync(People, PartiesHost.Json(new { dryRun = true, rows = new object[] { new { firstName = "A", lastName = "B" } } }));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        // A column that a create does not take is an error of the row, never ignored.
        var unknown = await ImportAsync(host, PartiesHost.CompanyImporter, Companies, true, new { name = "Acme", kind = "legalEntity", city = "Brno" });
        Assert.Equal([(1, "city", "Eolent.Validation.UnknownValue")], Errors(unknown));
    }

    [Fact]
    [Trait("requirement", "IM1")]
    [Trait("requirement", "C2")]
    public async Task A_row_with_an_address_creates_the_company_with_it_as_the_primary_one()
    {
        await using var host = Host();
        var row = new { name = "Acme", kind = "legalEntity", addressLine1 = "Main 1", addressCity = "Brno", addressPostalCode = "60200", addressCountry = "cz" };
        var wrong = new object[]
        {
            new { name = "No country", kind = "legalEntity", addressLine1 = "Main 1", addressCity = "Brno" },
            new { name = "Wrong country", kind = "legalEntity", country = "CZ", addressLine1 = "Main 1", addressCity = "Brno", addressCountry = "Czechia" },
        };

        var refused = await ImportAsync(host, PartiesHost.Admin, Companies, false, [row, .. wrong]);
        // A missing country fails both rules of an address, as it does when an address is added.
        Assert.Equal([(2, "addressCountry", "Eolent.Validation.Required"), (2, "addressCountry", "Eolent.Validation.Invalid"), (3, "addressCountry", "Eolent.Validation.Invalid")], Errors(refused));
        Assert.Equal(0, await CountAsync<CompanyAddress>(host));

        var created = await ImportAsync(host, PartiesHost.Admin, Companies, false, row);
        Assert.Equal(1, Int(created, "created"));
        Assert.Equal(1, await CountAsync<CompanyAddress>(host));
    }

    [Fact]
    [Trait("requirement", "C2")]
    public async Task A_create_with_an_address_is_refused_with_the_pointer_of_the_field_and_creates_nothing()
    {
        await using var host = Host();
        foreach (var (country, codes) in new[] { ((string?)null, new[] { "Eolent.Validation.Required", "Eolent.Validation.Invalid" }), ("XXX", ["Eolent.Validation.Invalid"]) })
        {
            var response = await host.Client(PartiesHost.Admin).PostAsync("/api/v1/companies", PartiesHost.Json(new { name = "Acme", kind = "legalEntity", country = "CZ", addressLine1 = "Main 1", addressCity = "Brno", addressCountry = country }));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var items = (await PartiesHost.ReadAsync(response)).GetProperty("errors").EnumerateArray().Select(static i => (i.GetProperty("pointer").GetString(), i.GetProperty("code").GetString())).ToList();
            Assert.Equal(codes.Select(static c => ((string?)"/addressCountry", (string?)c)), items);
        }

        Assert.Equal(0, await CountAsync<Company>(host));
        var created = await host.Client(PartiesHost.Admin).PostAsync("/api/v1/companies", PartiesHost.Json(new { name = "Acme", kind = "legalEntity", addressLine1 = "Main 1", addressCity = "Brno", addressCountry = "cz" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var address = Assert.Single((await PartiesHost.ReadAsync(created)).GetProperty("addresses").EnumerateArray());
        Assert.Equal(("registeredOffice", "CZ", true), (address.GetProperty("type").GetString(), address.GetProperty("country").GetString(), address.GetProperty("isPrimary").GetBoolean()));
    }

    private static async Task<JsonElement> ImportAsync(PartiesHost host, Guid subject, string path, bool dryRun, params object[] rows)
    {
        var response = await host.Client(subject).PostAsync(path, PartiesHost.Json(new { dryRun, rows }));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await PartiesHost.ReadAsync(response);
    }

    private static int Int(JsonElement answer, string name) => answer.GetProperty(name).GetInt32();

    private static List<(int Row, string? Field, string Code)> Errors(JsonElement answer)
        => [.. answer.GetProperty("errors").EnumerateArray().Select(static e => (e.GetProperty("row").GetInt32(), e.TryGetProperty("field", out var field) ? field.GetString() : null, e.GetProperty("code").GetString()!))];

    private static async Task<int> CountAsync<T>(PartiesHost host)
        where T : class
    {
        using var scope = host.Services.CreateScope();
        using var tenant = AmbientTenantContext.Use(ConformanceFixture.TenantA);
        return await scope.ServiceProvider.GetRequiredService<EolentDbContext>().Set<T>().CountAsync();
    }

    // What was saved to be published: a module event by its type, an audit entry as "kind[:action] ResourceType".
    private static async Task<List<string>> OutboxAsync(PartiesHost host)
    {
        using var scope = host.Services.CreateScope();
        using var tenant = AmbientTenantContext.Use(ConformanceFixture.TenantA);
        var rows = await scope.ServiceProvider.GetRequiredService<EolentDbContext>().Outbox.AsNoTracking().Select(static r => new { r.Type, r.Json }).ToListAsync();
        return [.. rows.Select(static r =>
        {
            if (r.Type.StartsWith("parties.", StringComparison.Ordinal))
            {
                return r.Type;
            }

            var data = JsonDocument.Parse(r.Json).RootElement.GetProperty("data");
            var kind = data.GetProperty("kind").GetString();
            var action = kind == "action" ? ":" + data.GetProperty("action").GetString() : string.Empty;
            return $"{kind}{action} {data.GetProperty("resource").GetProperty("type").GetString()}";
        })];
    }
}
