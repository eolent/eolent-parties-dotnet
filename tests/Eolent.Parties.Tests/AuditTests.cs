using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Eolent.Parties.Tests;

/// <summary>What the audit log keeps of a party (PRD D3): that a fact changed, never the fact, because the log is append-only and erasure cannot reach it.</summary>
public sealed class AuditTests : IDisposable
{
    private readonly PartiesHost _host = new(audit: true);

    public void Dispose() => _host.DisposeAsync().AsTask().GetAwaiter().GetResult();

    [Fact]
    [Trait("requirement", "D3")]
    public async Task No_audit_entry_holds_a_personal_fact_of_a_party_from_creation_to_erasure()
    {
        var client = _host.Client(PartiesHost.Admin);

        // Every value given below is unmistakable, so it is found wherever it leaks. The second value of each pair is the changed one.
        var (company, etag) = await SendAsync(client, HttpMethod.Post, "/api/v1/companies", new
        {
            name = "Quillfeather Trading",
            kind = "naturalPerson",
            registrationNumber = "REG70000001",
            taxNumber = "TAX70000002",
            country = "CZ",
            email = "quillfeather@example.com",
            phone = "+420700000003",
            note = "Quillnote one",
        });
        var companyUrl = "/api/v1/companies/" + Id(company);
        (company, etag) = await SendAsync(client, HttpMethod.Patch, companyUrl, new
        {
            name = "Ravenbrook Trading",
            registrationNumber = "REG70000004",
            taxNumber = "TAX70000005",
            email = "ravenbrook@example.com",
            phone = "+420700000006",
            note = "Ravennote two",
        }, etag);
        (company, etag) = await SendAsync(client, HttpMethod.Post, companyUrl + "/addresses", new { type = "postal", line1 = "Thistlewood Lane 1", line2 = "Annex Vellum", city = "Marrowford", postalCode = "PC70007", region = "Glenmoor", country = "CZ" }, etag);
        var addressUrl = companyUrl + "/addresses/" + company.GetProperty("addresses")[0].GetProperty("id").GetString();
        (company, etag) = await SendAsync(client, HttpMethod.Patch, addressUrl, new { line1 = "Bramblegate 2", line2 = "Wing Cobalt", city = "Ashenvale", postalCode = "PC70008", region = "Fenwick" }, etag);
        (company, etag) = await SendAsync(client, HttpMethod.Delete, addressUrl, null, etag);
        (company, etag) = await SendAsync(client, HttpMethod.Post, companyUrl + "/addresses", new { type = "postal", line1 = "Cinderpath 3", city = "Hollowmere", country = "CZ" }, etag);

        (company, etag) = await SendAsync(client, HttpMethod.Post, companyUrl + "/numbers", new { type = "other", value = "NUM70000011", country = "CZ", label = "Kestrelpermit" }, etag);
        var numberUrl = companyUrl + "/numbers/" + company.GetProperty("numbers")[0].GetProperty("id").GetString();
        (company, etag) = await SendAsync(client, HttpMethod.Patch, numberUrl, new { value = "NUM70000012", label = "Falconpermit" }, etag);
        (company, etag) = await SendAsync(client, HttpMethod.Delete, numberUrl, null, etag);
        (company, etag) = await SendAsync(client, HttpMethod.Post, companyUrl + "/numbers", new { type = "vat", value = "NUM70000013", country = "SK" }, etag);

        var (person, personTag) = await SendAsync(client, HttpMethod.Post, "/api/v1/people", new { firstName = "Isaveth", lastName = "Quillfeather", title = "Magistra", email = "isaveth@example.com", phone = "+420700000009", note = "Isanote one" });
        var personUrl = "/api/v1/people/" + Id(person);
        (person, personTag) = await SendAsync(client, HttpMethod.Patch, personUrl, new { firstName = "Orsolya", lastName = "Ravenbrook", title = "Doctrix", email = "orsolya@example.com", phone = "+420700000010", note = "Orsonote two" }, personTag);

        // A namesake, confirmed: its own audit rows.
        await SendAsync(client, HttpMethod.Post, "/api/v1/people", new { firstName = "Orsolya", lastName = "Ravenbrook", confirmDistinct = true });

        // Confirmed by the key of the warning instead: the entry of the person says which warning was passed.
        using var refused = await client.PostAsync("/api/v1/people", PartiesHost.Json(new { firstName = "Orsolya", lastName = "Ravenbrook" }));
        using var warned = new HttpRequestMessage(HttpMethod.Post, "/api/v1/people") { Content = PartiesHost.Json(new { firstName = "Orsolya", lastName = "Ravenbrook" }) };
        warned.Headers.Add("Eolent-Confirm", (await PartiesHost.ReadAsync(refused)).GetProperty("errors")[0].GetProperty("confirm").GetString());
        warned.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var saved = await client.SendAsync(warned);
        Assert.Equal(System.Net.HttpStatusCode.Created, saved.StatusCode);

        (company, etag) = await SendAsync(client, HttpMethod.Patch, companyUrl, new { personId = Id(person) }, etag);
        var names = await SendAsync(client, HttpMethod.Post, "/api/v1/relationship-names/starting-set", null);
        var (membership, memberTag) = await SendAsync(client, HttpMethod.Post, "/api/v1/memberships", new { companyId = Id(company), personId = Id(person), relationshipNameId = Id(names.Body.GetProperty("items")[0]), validFrom = "2026-01-01", position = "Deputy of Isaveth" });
        await SendAsync(client, HttpMethod.Patch, "/api/v1/memberships/" + Id(membership), new { position = "Envoy of Orsolya" }, memberTag);
        await SendAsync(client, HttpMethod.Post, companyUrl + "/erase", null, etag);

        var entries = await EntriesAsync();
        var log = string.Join('\n', entries.Select(static e => e.GetRawText()));
        string[] given =
        [
            "Quillfeather", "Ravenbrook", "REG70000001", "REG70000004", "TAX70000002", "TAX70000005", "+420700000003", "+420700000006", "700000003", "700000006", "Quillnote", "Ravennote",
            "Thistlewood", "Vellum", "Marrowford", "PC70007", "Glenmoor", "Bramblegate", "Cobalt", "Ashenvale", "PC70008", "Fenwick", "Cinderpath", "Hollowmere",
            "NUM70000011", "NUM70000012", "NUM70000013", "Kestrelpermit", "Falconpermit", "Isaveth", "Orsolya", "Magistra", "Doctrix", "700000009", "700000010", "Isanote", "Orsonote", "Deputy of", "Envoy of",
        ];
        var leaked = given.Where(v => log.Contains(v, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(leaked.Count == 0, "The audit log holds: " + string.Join(", ", leaked));

        // The entry still says which property changed.
        Assert.Subset(Redacted(entries, "Parties.Company", "create"), Paths("name", "registrationNumber", "taxNumber", "taxKey", "taxClaim", "email", "phone", "note"));
        Assert.Subset(Redacted(entries, "Parties.Company", "update"), Paths("name", "registrationNumber", "taxNumber", "email", "phone", "note"));
        Assert.Subset(Redacted(entries, "Parties.CompanyAddress", "create"), Paths("line1", "line2", "city", "postalCode", "region"));
        Assert.Subset(Redacted(entries, "Parties.CompanyAddress", "update"), Paths("line1", "line2", "city", "postalCode", "region"));
        Assert.Contains(entries, static e => Is(e, "Parties.CompanyAddress", "delete"));
        Assert.Subset(Redacted(entries, "Parties.CompanyNumber", "create"), Paths("value", "valueKey", "label"));
        Assert.Subset(Redacted(entries, "Parties.CompanyNumber", "update"), Paths("value", "valueKey", "label"));
        Assert.Subset(Redacted(entries, "Parties.Person", "create"), Paths("firstName", "lastName", "title", "email", "phone", "note"));
        Assert.Subset(Redacted(entries, "Parties.Person", "update"), Paths("firstName", "lastName", "title", "email", "phone", "note"));
        Assert.Subset(Redacted(entries, "Parties.Membership", "create"), Paths("position"));
        Assert.Subset(Redacted(entries, "Parties.Membership", "update"), Paths("position"));
        Assert.Contains(entries, static e => Is(e, "Parties.PersonDistinctPair", "create"));
        Assert.Contains(entries, static e => Is(e, "Parties.Person", "create") && e.TryGetProperty("confirmed", out var passed) && passed[0].GetProperty("code").GetString() == "Parties.Person.NameExists");

        // What is not a personal fact stays readable.
        Assert.Contains("naturalPerson", log, StringComparison.Ordinal);
        Assert.Contains("\"CZ\"", log, StringComparison.Ordinal);
    }

    private static HashSet<string> Paths(params string[] names) => [.. names.Select(static n => "/" + n)];

    private static bool Is(JsonElement entry, string type, string kind) => entry.GetProperty("resource").GetProperty("type").GetString() == type && entry.GetProperty("kind").GetString() == kind;

    private static HashSet<string> Redacted(IEnumerable<JsonElement> entries, string type, string kind) =>
    [
        .. entries.Where(e => Is(e, type, kind) && e.TryGetProperty("changes", out _)).SelectMany(static e => e.GetProperty("changes").EnumerateArray())
            .Where(static c => c.TryGetProperty("redacted", out var redacted) && redacted.GetBoolean()).Select(static c => c.GetProperty("path").GetString()!),
    ];

    // The entries as the unit of work saved them for the log: the data of the audit events in the outbox.
    private async Task<List<JsonElement>> EntriesAsync()
    {
        await using var scope = _host.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<EolentDbContext>().Set<OutboxRow>().AsNoTracking().Where(static r => r.Type == "audit.entry.recorded").ToListAsync();
        return [.. rows.Select(static r => JsonDocument.Parse(r.Json).RootElement.GetProperty("data").Clone())];
    }

    private static string Id(JsonElement body) => body.GetProperty("id").GetString()!;

    private async Task<(JsonElement Body, string? ETag)> SendAsync(HttpClient client, HttpMethod method, string url, object? body, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = PartiesHost.Json(body, method == HttpMethod.Patch ? "application/merge-patch+json" : "application/json");
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (method == HttpMethod.Post)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString());
        }

        var response = await client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, $"{method} {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()} {string.Join(Environment.NewLine, _host.Errors)}");
        return (await PartiesHost.ReadAsync(response), response.Headers.ETag?.Tag);
    }
}
