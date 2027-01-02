using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Tenants;
using Eolent.Kernel.Testing;
using Eolent.Parties.Contracts;
using Eolent.Parties.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Eolent.Parties.Tests;

/// <summary>What the Parties endpoints do over HTTP in the real pipeline: the version precondition (X1), idempotency keys (X2), permissions, the tenant boundary (C5) and what a read shows (P2, D2, K2).</summary>
public sealed class HttpTests : IDisposable
{
    private readonly PartiesHost _host = new();

    public void Dispose() => _host.DisposeAsync().AsTask().GetAwaiter().GetResult();

    private static HttpRequestMessage Request(HttpMethod method, string url, object? body = null, string? ifMatch = null, string? idempotencyKey = null, string contentType = "application/json")
    {
        var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = PartiesHost.Json(body, contentType);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        return request;
    }

    private async Task<HttpResponseMessage> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.Created)
    {
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode} instead of {(int)expected}: {await response.Content.ReadAsStringAsync()} {string.Join(Environment.NewLine, _host.Errors)}");
        return response;
    }

    private static async Task<(string Id, string ETag)> CreateCompanyAsync(HttpClient client, string name = "Acme")
    {
        var response = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name, kind = "legalEntity" }, idempotencyKey: Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await PartiesHost.ReadAsync(response)).GetProperty("id").GetString()!, response.Headers.ETag!.Tag);
    }

    [Fact]
    [Trait("requirement", "P3")]
    public async Task A_namesake_is_a_warning_that_is_confirmed_by_its_key()
    {
        var client = _host.Client(PartiesHost.Admin);
        var body = new { firstName = "Vera", lastName = "Dvojata" };
        await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", body, idempotencyKey: "w1")));

        async Task<string?> KeyAsync(HttpClient caller, string idempotencyKey, string? confirm = null)
        {
            var request = Request(HttpMethod.Post, "/api/v1/people", body, idempotencyKey: idempotencyKey);
            if (confirm is not null)
            {
                request.Headers.Add("Eolent-Confirm", confirm);
            }

            var response = await OkAsync(await caller.SendAsync(request), HttpStatusCode.BadRequest);
            var item = (await PartiesHost.ReadAsync(response)).GetProperty("errors")[0];
            Assert.Equal("Parties.Person.NameExists", item.GetProperty("code").GetString());
            return item.TryGetProperty("confirm", out var key) ? key.GetString() : null;
        }

        var seen = await KeyAsync(client, "w2");
        Assert.NotNull(seen);
        Assert.Equal(seen, await KeyAsync(client, "w3", "not-the-key"));

        // Who may not confirm gets no key, and a key sent anyway does not count.
        var clerk = _host.Client(PartiesHost.PeopleClerk);
        Assert.Null(await KeyAsync(clerk, "w4"));
        Assert.Null(await KeyAsync(clerk, "w5", seen));

        // Another namesake was added since: the old key no longer names what there is, so it is asked again.
        await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { body.firstName, body.lastName, confirmDistinct = true }, idempotencyKey: "w6")));
        var now = await KeyAsync(client, "w7", seen);
        Assert.NotEqual(seen, now);

        var confirmed = Request(HttpMethod.Post, "/api/v1/people", body, idempotencyKey: "w8");
        confirmed.Headers.Add("Eolent-Confirm", now!);
        await OkAsync(await client.SendAsync(confirmed));

        // A change of a name is warned and confirmed the same way.
        var created = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = "Vera", lastName = "Jina" }, idempotencyKey: "w9")));
        var url = "/api/v1/people/" + (await PartiesHost.ReadAsync(created)).GetProperty("id").GetString();
        var tag = created.Headers.ETag!.Tag;
        var refused = await OkAsync(await client.SendAsync(Request(HttpMethod.Patch, url, new { body.lastName }, tag, contentType: "application/merge-patch+json")), HttpStatusCode.BadRequest);
        var change = Request(HttpMethod.Patch, url, new { body.lastName }, tag, contentType: "application/merge-patch+json");
        change.Headers.Add("Eolent-Confirm", (await PartiesHost.ReadAsync(refused)).GetProperty("errors")[0].GetProperty("confirm").GetString());
        await OkAsync(await client.SendAsync(change), HttpStatusCode.OK);
    }

    [Fact]
    [Trait("requirement", "X1")]
    public async Task A_change_needs_the_version_the_user_saw_and_a_stale_one_is_refused()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (id, etag) = await CreateCompanyAsync(client);
        var url = $"/api/v1/companies/{id}";
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(Request(HttpMethod.Patch, url, new { name = "New" }, contentType: "application/merge-patch+json"))).StatusCode);

        var changed = await client.SendAsync(Request(HttpMethod.Patch, url, new { name = "New" }, etag, contentType: "application/merge-patch+json"));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(etag, changed.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(Request(HttpMethod.Patch, url, new { name = "Stale" }, etag, contentType: "application/merge-patch+json"))).StatusCode);

        // The other changes need it too: deactivating, adding an address, erasing.
        var current = changed.Headers.ETag.Tag;
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(Request(HttpMethod.Post, url + "/deactivate"))).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(Request(HttpMethod.Post, url + "/deactivate", ifMatch: etag))).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(Request(HttpMethod.Post, url + "/addresses", new { type = "postal", line1 = "x", city = "y", country = "CZ" }, idempotencyKey: "a1"))).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(Request(HttpMethod.Post, url + "/erase", idempotencyKey: "e1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Post, url + "/deactivate", ifMatch: current))).StatusCode);
    }

    [Fact]
    [Trait("requirement", "X1")]
    public async Task The_precondition_is_answered_before_a_body_that_is_not_json()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (id, etag) = await CreateCompanyAsync(client);
        var url = $"/api/v1/companies/{id}";
        foreach (var path in new[] { url, url + "/addresses/" + Guid.NewGuid() })
        {
            var stale = new HttpRequestMessage(HttpMethod.Patch, path) { Content = new StringContent("not json", System.Text.Encoding.UTF8, "application/merge-patch+json") };
            stale.Headers.TryAddWithoutValidation("If-Match", "\"stale\"");
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(stale)).StatusCode);
            var missing = new HttpRequestMessage(HttpMethod.Patch, path) { Content = new StringContent("not json", System.Text.Encoding.UTF8, "application/merge-patch+json") };
            Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.SendAsync(missing)).StatusCode);
        }

        var add = new HttpRequestMessage(HttpMethod.Post, url + "/addresses") { Content = new StringContent("not json", System.Text.Encoding.UTF8, "application/json") };
        add.Headers.TryAddWithoutValidation("If-Match", "\"stale\"");
        add.Headers.TryAddWithoutValidation("Idempotency-Key", "k-order");
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(add)).StatusCode);
        Assert.NotEmpty(etag);
    }

    [Fact]
    [Trait("requirement", "X1")]
    [Trait("requirement", "C9")]
    public async Task Every_change_reads_a_partial_application_json_body_as_a_merge_patch()
    {
        // The OpenAPI description lists no required property for a PATCH body in either content type: each endpoint keeps what the body leaves out.
        var client = _host.Client(PartiesHost.Admin);
        async Task<(System.Text.Json.JsonElement Body, string ETag)> PatchAsync(string url, object body, string etag)
        {
            var response = await OkAsync(await client.SendAsync(Request(HttpMethod.Patch, url, body, etag)), HttpStatusCode.OK);
            return (await PartiesHost.ReadAsync(response), response.Headers.ETag!.Tag);
        }

        async Task<string> ETagAsync(string url) => (await OkAsync(await client.GetAsync(url), HttpStatusCode.OK)).Headers.ETag!.Tag;

        var (companyId, companyTag) = await CreateCompanyAsync(client, "Partial Ltd");
        var (company, _) = await PatchAsync($"/api/v1/companies/{companyId}", new { name = "Partial Renamed" }, companyTag);
        Assert.Equal("Partial Renamed", company.GetProperty("name").GetString());
        Assert.Equal("legalEntity", company.GetProperty("kind").GetString());

        var added = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/companies/{companyId}/addresses", new { type = "postal", line1 = "Main 1", city = "Brno", country = "CZ" }, await ETagAsync($"/api/v1/companies/{companyId}"), "pa-1")));
        var addressId = (await PartiesHost.ReadAsync(added)).GetProperty("addresses")[0].GetProperty("id").GetString();
        var (withAddress, _) = await PatchAsync($"/api/v1/companies/{companyId}/addresses/{addressId}", new { city = "Praha" }, added.Headers.ETag!.Tag);
        var address = withAddress.GetProperty("addresses")[0];
        Assert.Equal(addressId, address.GetProperty("id").GetString()); // An edit keeps the address and its identifier (C9).
        Assert.Equal("Praha", address.GetProperty("city").GetString());
        Assert.Equal("Main 1", address.GetProperty("line1").GetString());

        var personId = (await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = "Jana", lastName = "Novak" }, idempotencyKey: "pp-1"))))).GetProperty("id").GetString();
        var (person, _) = await PatchAsync($"/api/v1/people/{personId}", new { email = "jana@example.com" }, await ETagAsync($"/api/v1/people/{personId}"));
        Assert.Equal("jana@example.com", person.GetProperty("email").GetString());
        Assert.Equal("Jana", person.GetProperty("firstName").GetString());

        var names = await PartiesHost.ReadAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/relationship-names/starting-set")));
        var nameId = names.GetProperty("items")[0].GetProperty("id").GetString();
        var code = names.GetProperty("items")[0].GetProperty("code").GetString();
        var (name, _) = await PatchAsync($"/api/v1/relationship-names/{nameId}", new { texts = new { en = "Renamed role" } }, await ETagAsync($"/api/v1/relationship-names/{nameId}"));
        Assert.Equal(code, name.GetProperty("code").GetString());

        var membershipId = (await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/memberships", new { companyId, personId, relationshipNameId = nameId, validFrom = "2020-01-01" }, idempotencyKey: "pm-1"))))).GetProperty("id").GetString();
        var (membership, _) = await PatchAsync($"/api/v1/memberships/{membershipId}", new { position = "Head of sales" }, await ETagAsync($"/api/v1/memberships/{membershipId}"));
        Assert.Equal("Head of sales", membership.GetProperty("position").GetString());
        Assert.Equal("2020-01-01", membership.GetProperty("validFrom").GetString());
    }

    [Fact]
    [Trait("requirement", "X2")]
    public async Task Creating_with_the_same_idempotency_key_twice_makes_one_company()
    {
        var client = _host.Client(PartiesHost.Admin);
        var body = new { name = "Once", kind = "legalEntity" };
        var first = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", body, idempotencyKey: "same-key"));
        var second = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", body, idempotencyKey: "same-key"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal((await PartiesHost.ReadAsync(first)).GetProperty("id").GetString(), (await PartiesHost.ReadAsync(second)).GetProperty("id").GetString());
        var list = await PartiesHost.ReadAsync(await client.GetAsync("/api/v1/companies"));
        Assert.Equal(1, list.GetProperty("items").GetArrayLength());
        var different = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "Other", kind = "legalEntity" }, idempotencyKey: "same-key"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, different.StatusCode);
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task A_user_without_the_permission_is_refused_and_a_reader_reads()
    {
        var reader = _host.Client(PartiesHost.Reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "X", kind = "legalEntity" }, idempotencyKey: "k"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/v1/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/v1/memberships")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _host.Client(PartiesHost.Admin).SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/v1/companies") { Headers = { Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "nonsense") } })).StatusCode);
    }

    [Fact]
    [Trait("requirement", "C5")]
    public async Task Another_tenant_sees_none_of_the_parties_and_a_foreign_id_is_a_404()
    {
        var alpha = _host.Client(PartiesHost.Admin);
        var beta = _host.Client(ConformanceFixture.UserB.Subject, ConformanceFixture.TenantB);
        var (id, _) = await CreateCompanyAsync(alpha);
        Assert.Equal(HttpStatusCode.NotFound, (await beta.GetAsync($"/api/v1/companies/{id}")).StatusCode);
        Assert.Equal(0, (await PartiesHost.ReadAsync(await beta.GetAsync("/api/v1/companies"))).GetProperty("items").GetArrayLength());
        Assert.Equal(1, (await PartiesHost.ReadAsync(await alpha.GetAsync("/api/v1/companies"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    [Trait("requirement", "C3")]
    public async Task A_duplicate_number_is_a_validation_error_that_names_the_existing_company()
    {
        var client = _host.Client(PartiesHost.Admin);
        var first = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "One", kind = "legalEntity", registrationNumber = "123 456", country = "CZ" }, idempotencyKey: "k1"));
        var id = (await PartiesHost.ReadAsync(first)).GetProperty("id").GetString();
        var second = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "Two", kind = "legalEntity", registrationNumber = "123456", country = "cz" }, idempotencyKey: "k2"));
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        var text = await second.Content.ReadAsStringAsync();
        Assert.Contains("Parties.Company.RegistrationNumberExists", text, StringComparison.Ordinal);
        Assert.True(text.Contains(id!, StringComparison.Ordinal), text);
    }

    [Fact]
    [Trait("requirement", "P2")]
    [Trait("requirement", "D2")]
    public async Task A_found_person_shows_the_companies_they_are_in_today_and_D2_deactivating_the_company_keeps_the_membership()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (companyId, companyTag) = await CreateCompanyAsync(client);
        var person = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = "Jan", lastName = "Nowak" }, idempotencyKey: "p1")));
        var personId = (await PartiesHost.ReadAsync(person)).GetProperty("id").GetString();
        var seeded = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/relationship-names/starting-set"));
        var names = await PartiesHost.ReadAsync(seeded);
        Assert.Equal(5, names.GetProperty("items").GetArrayLength());
        var director = names.GetProperty("items").EnumerateArray().Single(n => n.GetProperty("code").GetString() == "director").GetProperty("id").GetString();
        var membership = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/memberships", new { companyId, personId, relationshipNameId = director, validFrom = "2020-01-01" }, idempotencyKey: "m1"));
        Assert.Equal(HttpStatusCode.Created, membership.StatusCode);
        var membershipId = (await PartiesHost.ReadAsync(membership)).GetProperty("id").GetString();

        var found = await PartiesHost.ReadAsync(await client.GetAsync("/api/v1/people?q=nowak"));
        var item = Assert.Single(found.GetProperty("items").EnumerateArray());
        Assert.Equal(companyId, Assert.Single(item.GetProperty("companyIds").EnumerateArray()).GetString());

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/companies/{companyId}/deactivate", ifMatch: companyTag))).StatusCode);
        var after = await PartiesHost.ReadAsync(await client.GetAsync($"/api/v1/memberships/{membershipId}"));
        Assert.True(after.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(JsonValueKindNull, after.GetProperty("validTo").ValueKind);
        Assert.Equal(0, (await PartiesHost.ReadAsync(await client.GetAsync("/api/v1/companies"))).GetProperty("items").GetArrayLength());
        Assert.Equal(1, (await PartiesHost.ReadAsync(await client.GetAsync("/api/v1/companies?filter[status]=active,deactivated"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    [Trait("requirement", "P2")]
    [Trait("requirement", "C4")]
    public async Task A_person_in_the_list_shows_the_companies_they_are_in_today_and_the_company_that_is_the_same_human()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (companyId, _) = await CreateCompanyAsync(client, "Zeta");
        var person = await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = "Marie", lastName = "Zeleny" }, idempotencyKey: "pl1"))));
        var personId = person.GetProperty("id").GetString();
        var alone = await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = "Karel", lastName = "Novy" }, idempotencyKey: "pl2"))));
        var human = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "Marie Zeleny", kind = "naturalPerson" }, idempotencyKey: "pl3"));
        var humanId = (await PartiesHost.ReadAsync(await OkAsync(human))).GetProperty("id").GetString();
        await OkAsync(await client.SendAsync(Request(HttpMethod.Patch, $"/api/v1/companies/{humanId}", new { personId }, human.Headers.ETag!.Tag)), HttpStatusCode.OK);
        var names = await PartiesHost.ReadAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/relationship-names/starting-set")));
        var director = names.GetProperty("items").EnumerateArray().Single(n => n.GetProperty("code").GetString() == "director").GetProperty("id").GetString();
        await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/memberships", new { companyId, personId, relationshipNameId = director, validFrom = "2020-01-01" }, idempotencyKey: "pm1")));

        foreach (var url in new[] { "/api/v1/people", "/api/v1/people?q=zeleny" })
        {
            var items = (await PartiesHost.ReadAsync(await client.GetAsync(url))).GetProperty("items").EnumerateArray().ToList();
            var item = items.Single(i => i.GetProperty("id").GetString() == personId);
            Assert.Equal(companyId, Assert.Single(item.GetProperty("companyIds").EnumerateArray()).GetString());
            Assert.Equal(humanId, item.GetProperty("linkedCompanyId").GetString());
        }

        var listed = (await PartiesHost.ReadAsync(await client.GetAsync("/api/v1/people"))).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == alone.GetProperty("id").GetString());
        Assert.Equal(0, listed.GetProperty("companyIds").GetArrayLength());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, listed.GetProperty("linkedCompanyId").ValueKind);
    }

    [Theory]
    [InlineData("/api/v1/companies")]
    [InlineData("/api/v1/people")]
    [Trait("requirement", "P2")]
    public async Task A_search_says_when_it_is_cut_and_its_pages_are_followed(string url)
    {
        var client = _host.Client(PartiesHost.Admin);
        for (var i = 1; i <= 5; i++)
        {
            object body = url.EndsWith("people", StringComparison.Ordinal) ? new { firstName = "Petr " + i, lastName = "Hledany" } : new { name = "Hledany " + i, kind = "legalEntity" };
            await OkAsync(await client.SendAsync(Request(HttpMethod.Post, url, body, idempotencyKey: "cut" + i)));
        }

        object other = url.EndsWith("people", StringComparison.Ordinal) ? new { firstName = "Jan", lastName = "Jiny" } : new { name = "Jiny", kind = "legalEntity" };
        await OkAsync(await client.SendAsync(Request(HttpMethod.Post, url, other, idempotencyKey: "cut0")));

        var query = url + "?q=hledany&limit=2&includeTotal=true&sort=-createdAt";
        var seen = new System.Collections.Generic.List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var response = await OkAsync(await client.GetAsync(cursor is null ? query : query + "&cursor=" + Uri.EscapeDataString(cursor)), HttpStatusCode.OK);
            var page = await PartiesHost.ReadAsync(response);
            Assert.Equal(5, page.GetProperty("totalCount").GetInt32());
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(static i => i.GetProperty("id").GetString()!));
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(5, seen.Distinct().Count());
        Assert.Equal(5, seen.Count);
    }

    [Fact]
    [Trait("requirement", "P2")]
    [Trait("requirement", "C4")]
    public async Task The_answers_of_a_change_to_a_person_show_the_same_links_as_the_person_itself()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (companyId, _) = await CreateCompanyAsync(client, "Eta");
        var created = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = "Hana", lastName = "Modra" }, idempotencyKey: "pw1")));
        var personId = (await PartiesHost.ReadAsync(created)).GetProperty("id").GetString();
        var human = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "Hana Modra", kind = "naturalPerson" }, idempotencyKey: "pw2")));
        var humanId = (await PartiesHost.ReadAsync(human)).GetProperty("id").GetString();
        await OkAsync(await client.SendAsync(Request(HttpMethod.Patch, $"/api/v1/companies/{humanId}", new { personId }, human.Headers.ETag!.Tag)), HttpStatusCode.OK);
        var names = await PartiesHost.ReadAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/relationship-names/starting-set")));
        var director = names.GetProperty("items").EnumerateArray().Single(n => n.GetProperty("code").GetString() == "director").GetProperty("id").GetString();
        await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/memberships", new { companyId, personId, relationshipNameId = director, validFrom = "2020-01-01" }, idempotencyKey: "pw3")));

        async Task<string> TagAsync() => (await client.GetAsync($"/api/v1/people/{personId}")).Headers.ETag!.Tag;

        void AssertLinks(System.Text.Json.JsonElement person, string? linked)
        {
            Assert.Equal(companyId, Assert.Single(person.GetProperty("companyIds").EnumerateArray()).GetString());
            Assert.Equal(linked, person.GetProperty("linkedCompanyId").GetString());
        }

        var changed = await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Patch, $"/api/v1/people/{personId}", new { note = "x" }, await TagAsync())), HttpStatusCode.OK));
        AssertLinks(changed, humanId);
        var deactivated = await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/people/{personId}/deactivate", ifMatch: await TagAsync())), HttpStatusCode.OK));
        AssertLinks(deactivated, humanId);
        var reactivated = await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/people/{personId}/reactivate", ifMatch: await TagAsync())), HttpStatusCode.OK));
        AssertLinks(reactivated, humanId);

        // Erasing erases the linked company too and nulls the link; the membership stays (D3).
        var erased = await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/people/{personId}/erase", ifMatch: await TagAsync(), idempotencyKey: "pw4")), HttpStatusCode.OK));
        AssertLinks(erased, null);
    }

    private const System.Text.Json.JsonValueKind JsonValueKindNull = System.Text.Json.JsonValueKind.Null;

    [Fact]
    [Trait("requirement", "K2")]
    public async Task The_company_lookup_returns_the_facts_other_modules_keep_with_the_primary_address()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (id, tag) = await CreateCompanyAsync(client, "Facts Ltd");
        var added = await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/companies/{id}/addresses", new { type = "registeredOffice", line1 = "Main 1", city = "Brno", country = "cz" }, tag, "a-1"));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var body = await PartiesHost.ReadAsync(added);
        Assert.True(body.GetProperty("addresses")[0].GetProperty("isPrimary").GetBoolean());
        Assert.Equal("CZ", body.GetProperty("addresses")[0].GetProperty("country").GetString());

        using var scope = _host.Services.CreateAsyncScope();
        using var tenant = Eolent.Kernel.Tenants.AmbientTenantContext.Use(ConformanceFixture.TenantA);
        var lookup = scope.ServiceProvider.GetRequiredService<Eolent.Parties.Contracts.ICompanyLookup>();
        var info = await lookup.GetAsync(Guid.Parse(id), default);
        Assert.Equal("Facts Ltd", info!.Name);
        Assert.Equal("Brno", info.PrimaryAddress!.City);
        Assert.Equal("active", info.Status);
        Assert.Empty(info.OtherAddresses);
    }

    [Fact]
    [Trait("requirement", "K3")]
    public async Task The_migration_side_needs_the_host_permission_and_ordinary_users_cannot_hold_it()
    {
        var (id, _) = await CreateCompanyAsync(_host.Client(PartiesHost.Admin));
        using (var scope = _host.Services.CreateAsyncScope())
        {
            using var tenant = Eolent.Kernel.Tenants.AmbientTenantContext.Use(ConformanceFixture.TenantA);
            using var caller = Eolent.Kernel.Authorization.AmbientCaller.Use(new Eolent.Kernel.Authorization.Caller(Eolent.Kernel.Authorization.PrincipalKind.User, PartiesHost.Admin, ConformanceFixture.TenantA));
            var migration = scope.ServiceProvider.GetRequiredService<Eolent.Parties.Contracts.IPartiesMigration>();

            // The tenant administrator holds every tenant permission, and this one is not a tenant permission.
            await Assert.ThrowsAsync<Eolent.Kernel.Errors.EolentException>(() => migration.ResolveAsync("company", "erp:1", default));
        }

        using (var scope = _host.Services.CreateAsyncScope())
        {
            using var tenant = Eolent.Kernel.Tenants.AmbientTenantContext.Use(ConformanceFixture.TenantA);
            using var caller = Eolent.Kernel.Authorization.AmbientCaller.Use(new Eolent.Kernel.Authorization.Caller(Eolent.Kernel.Authorization.PrincipalKind.Host, PartiesHost.Operator, ConformanceFixture.TenantA));
            var migration = scope.ServiceProvider.GetRequiredService<Eolent.Parties.Contracts.IPartiesMigration>();
            await migration.AttachLegacyIdAsync("company", Guid.Parse(id), "erp:1", default);
            Assert.Equal(Guid.Parse(id), (await migration.ResolveAsync("company", "erp:1", default)).Id);
        }
    }

    [Fact]
    [Trait("requirement", "M6")]
    public async Task Ending_a_membership_with_a_subordinate_is_a_validation_error_over_HTTP()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (companyId, _) = await CreateCompanyAsync(client);
        var names = await PartiesHost.ReadAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/relationship-names/starting-set")));
        var role = names.GetProperty("items")[0].GetProperty("id").GetString();
        async Task<(string Id, string Tag)> LinkAsync(string first, string last, string? boss, string key)
        {
            var person = await PartiesHost.ReadAsync(await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = first, lastName = last }, idempotencyKey: "p" + key))));
            var response = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/memberships", new { companyId, personId = person.GetProperty("id").GetString(), relationshipNameId = role, validFrom = "2026-01-01", reportsToMembershipId = boss }, idempotencyKey: "m" + key));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return ((await PartiesHost.ReadAsync(response)).GetProperty("id").GetString()!, response.Headers.ETag!.Tag);
        }

        var (bossId, bossTag) = await LinkAsync("Anna", "Boss", null, "1");
        await LinkAsync("Bob", "Worker", bossId, "2");
        var refused = await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/memberships/{bossId}/end", new { validTo = "2026-06-30" }, bossTag));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("Parties.Membership.HasCurrentSubordinates", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var tree = await PartiesHost.ReadAsync(await client.GetAsync($"/api/v1/companies/{companyId}/hierarchy"));
        Assert.Equal(2, tree.GetProperty("items").GetArrayLength());
    }

    [Fact]
    [Trait("requirement", "C6")]
    public async Task The_list_shows_duplicate_tax_numbers_and_a_second_company_with_one_is_refused_over_http_with_the_first()
    {
        var client = _host.Client(PartiesHost.Admin);
        var first = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "One", kind = "legalEntity", taxNumber = "12345678", country = "CZ" }, idempotencyKey: "d1")));
        var firstId = (await PartiesHost.ReadAsync(first)).GetProperty("id").GetString()!;
        var refused = await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "Two", kind = "legalEntity", taxNumber = "CZ12345678", country = "SK" }, idempotencyKey: "d2"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = await refused.Content.ReadAsStringAsync();
        Assert.Contains("Parties.Company.TaxNumberExists", problem, StringComparison.Ordinal);
        Assert.Contains(firstId, problem, StringComparison.Ordinal);
        Assert.DoesNotContain("taxKey", await first.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            using var tenant = AmbientTenantContext.Use(ConformanceFixture.TenantA);
            var db = scope.ServiceProvider.GetRequiredService<EolentDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Add(new Company { Id = Guid.CreateVersion7(), Name = "Old duplicate", TaxNumber = "CZ12345678", TaxKey = "CZ12345678", Country = "CZ", CreatedAt = now, UpdatedAt = now });
            db.Add(new Company { Id = Guid.CreateVersion7(), Name = "Alone", TaxNumber = "555", TaxKey = "CZ555", TaxClaim = "CZ555", Country = "CZ", CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
        }

        async Task<string[]> NamesAsync(string query)
        {
            var response = await OkAsync(await client.GetAsync("/api/v1/companies?" + query), HttpStatusCode.OK);
            return [.. (await PartiesHost.ReadAsync(response)).GetProperty("items").EnumerateArray().Select(static c => c.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];
        }

        Assert.Equal(["Old duplicate", "One"], await NamesAsync("filter[duplicateTaxNumber]=true"));
        Assert.Equal(["Alone", "Old duplicate", "One"], await NamesAsync("filter[duplicateTaxNumber]=false"));
        Assert.Equal(["Old duplicate"], await NamesAsync("filter[duplicateTaxNumber]=true&q=Old"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/companies?filter[duplicateTaxNumber]=maybe")).StatusCode);
    }

    [Fact]
    [Trait("requirement", "C6")]
    public async Task Loading_old_data_refuses_the_second_company_with_the_number_and_names_the_first()
    {
        // A migration run loads through the writer (or the create operation) and attaches the legacy identifier: the refusal it gets names the company its references go to.
        await using var scope = _host.Services.CreateAsyncScope();
        using var tenant = AmbientTenantContext.Use(ConformanceFixture.TenantA);
        var writer = scope.ServiceProvider.GetRequiredService<IPartyWriter>();
        var first = await writer.CreateCompanyAsync(Guid.CreateVersion7(), new NewCompany("Customer role", "legalEntity", TaxNumber: "12345678", Country: "CZ"), default);
        var refused = await Assert.ThrowsAsync<EolentValidationException>(() => writer.CreateCompanyAsync(Guid.CreateVersion7(), new NewCompany("Supplier role", "legalEntity", TaxNumber: "CZ12345678", Country: "CZ"), default));
        Assert.Equal(first.Id, Assert.Single(refused.Items).Arguments!["existingId"]);
        Assert.Equal("12345678", first.TaxNumber);
    }

    [Fact]
    [Trait("requirement", "C7")]
    public async Task A_company_is_created_with_its_person_over_http_and_erasing_the_person_erases_it()
    {
        var client = _host.Client(PartiesHost.Admin);
        var person = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/people", new { firstName = "Jan", lastName = "Nowak" }, idempotencyKey: "c7p")));
        var personId = (await PartiesHost.ReadAsync(person)).GetProperty("id").GetString()!;
        var created = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "Jan Nowak", kind = "naturalPerson", personId }, idempotencyKey: "c7c")));
        var company = await PartiesHost.ReadAsync(created);
        Assert.Equal(personId, company.GetProperty("personId").GetString());
        var companyUrl = "/api/v1/companies/" + company.GetProperty("id").GetString();

        await OkAsync(await client.SendAsync(Request(HttpMethod.Post, $"/api/v1/people/{personId}/erase", ifMatch: person.Headers.ETag!.Tag, idempotencyKey: "c7e")), HttpStatusCode.OK);

        var erased = await PartiesHost.ReadAsync(await client.GetAsync(companyUrl));
        Assert.True(erased.GetProperty("isErased").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, erased.GetProperty("personId").ValueKind);
    }

    [Fact]
    [Trait("requirement", "C7")]
    public async Task Creating_a_linked_company_needs_the_permission_to_read_people_over_http_and_through_the_writer()
    {
        var client = _host.Client(PartiesHost.CompanyClerk);
        var body = new { name = "Jan Nowak", kind = "naturalPerson", personId = Guid.NewGuid() };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", body, idempotencyKey: "c7f"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(Request(HttpMethod.Post, "/api/v1/companies", new { name = "Jan Nowak", kind = "naturalPerson" }, idempotencyKey: "c7g"))).StatusCode);

        // The writer checks the same permission of the current principal: none here, as in a job with no caller.
        await using var scope = _host.Services.CreateAsyncScope();
        using var tenant = AmbientTenantContext.Use(ConformanceFixture.TenantA);
        var writer = scope.ServiceProvider.GetRequiredService<IPartyWriter>();
        await Assert.ThrowsAsync<EolentException>(() => writer.CreateCompanyAsync(Guid.CreateVersion7(), new NewCompany("Jan", "naturalPerson", PersonId: Guid.NewGuid()), default));
    }

    [Fact]
    [Trait("requirement", "C8")]
    public async Task Further_numbers_are_added_searched_changed_removed_and_erased_over_http()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (id, etag) = await CreateCompanyAsync(client, "Numbered");
        var url = $"/api/v1/companies/{id}";
        var added = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, url + "/numbers", new { type = "vat", value = "4455", country = "SK" }, etag, "n1")));
        var company = await PartiesHost.ReadAsync(added);
        var numberId = company.GetProperty("numbers")[0].GetProperty("id").GetString();

        async Task<int> FoundAsync(string q) => (await PartiesHost.ReadAsync(await client.GetAsync("/api/v1/companies?q=" + q))).GetProperty("items").GetArrayLength();

        Assert.Equal(1, await FoundAsync("4455"));
        Assert.Equal(1, await FoundAsync("SK4455"));

        var changed = await OkAsync(await client.SendAsync(Request(HttpMethod.Patch, url + "/numbers/" + numberId, new { value = "66" }, added.Headers.ETag!.Tag, contentType: "application/merge-patch+json")), HttpStatusCode.OK);
        Assert.Equal("66", (await PartiesHost.ReadAsync(changed)).GetProperty("numbers")[0].GetProperty("value").GetString());
        var removed = await OkAsync(await client.SendAsync(Request(HttpMethod.Delete, url + "/numbers/" + numberId, ifMatch: changed.Headers.ETag!.Tag)), HttpStatusCode.OK);
        Assert.Equal(0, (await PartiesHost.ReadAsync(removed)).GetProperty("numbers").GetArrayLength());

        var again = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, url + "/numbers", new { type = "lei", value = "LEI1" }, removed.Headers.ETag!.Tag, "n2")));
        var erased = await OkAsync(await client.SendAsync(Request(HttpMethod.Post, url + "/erase", ifMatch: again.Headers.ETag!.Tag, idempotencyKey: "n3")), HttpStatusCode.OK);
        Assert.Equal(0, (await PartiesHost.ReadAsync(erased)).GetProperty("numbers").GetArrayLength());
        var refused = await client.SendAsync(Request(HttpMethod.Post, url + "/numbers", new { type = "lei", value = "LEI1" }, erased.Headers.ETag!.Tag, "n4"));
        Assert.Contains("Parties.Company.Erased", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var reader = _host.Client(PartiesHost.Reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.SendAsync(Request(HttpMethod.Post, url + "/numbers", new { type = "lei", value = "L" }, "\"x\"", "n5"))).StatusCode);
    }

    [Fact]
    public async Task A_refused_value_names_its_field_so_a_form_can_show_it_there()
    {
        var client = _host.Client(PartiesHost.Admin);
        var (id, etag) = await CreateCompanyAsync(client, "Pointed");
        var url = $"/api/v1/companies/{id}";
        var tooLong = new string('9', 51);

        async Task PointsAtAsync(string pointer, HttpRequestMessage request)
        {
            var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var errors = (await PartiesHost.ReadAsync(response)).GetProperty("errors").EnumerateArray().ToList();
            Assert.Contains(errors, e => e.TryGetProperty("pointer", out var at) && at.GetString() == pointer);
        }

        await PointsAtAsync("/value", Request(HttpMethod.Post, url + "/numbers", new { type = "lei", value = "" }, etag, "p1"));
        await PointsAtAsync("/value", Request(HttpMethod.Post, url + "/numbers", new { type = "lei", value = tooLong }, etag, "p2"));
        await PointsAtAsync("/personId", Request(HttpMethod.Post, "/api/v1/companies", new { name = "A", kind = "legalEntity", personId = Guid.NewGuid() }, idempotencyKey: "p3"));
        await PointsAtAsync("/taxNumber", Request(HttpMethod.Post, "/api/v1/companies", new { name = "A", kind = "legalEntity", taxNumber = tooLong }, idempotencyKey: "p4"));
        await PointsAtAsync("/registrationNumber", Request(HttpMethod.Post, "/api/v1/companies", new { name = "A", kind = "legalEntity", registrationNumber = tooLong }, idempotencyKey: "p5"));
    }
}
