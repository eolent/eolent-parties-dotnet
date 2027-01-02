using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Events;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Outbox;
using Eolent.Kernel.Persistence;
using Eolent.Parties.Application;
using Eolent.Parties.Domain;

namespace Eolent.Parties.Tests;

/// <summary>The use cases of companies, with the store replaced by a list in memory: the rules of the module are tested without a database. Each test names the PRD requirement it proves.</summary>
public sealed class CompanyServiceTests
{
    internal sealed class MemoryStore : ICompanyStore
    {
        public List<Company> Rows { get; } = [];

        public Task<Company?> GetAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Rows.SingleOrDefault(r => r.Id == id));

        public Task<IReadOnlyList<Company>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<Company>>([.. Rows.Where(r => ids.Contains(r.Id))]);

        public Task<IReadOnlyList<Company>> SearchAsync(string text, int limit, bool includeDeactivated, CancellationToken cancellationToken, bool duplicateTaxNumber = false)
            => Task.FromResult<IReadOnlyList<Company>>([.. Rows.Where(r => !r.IsErased && (includeDeactivated || r.IsActive) && r.Name.Contains(text, StringComparison.Ordinal)).Take(limit)]);

        public Task<Guid?> FindByRegistrationNumberAsync(string country, string number, Guid? except, CancellationToken cancellationToken)
            => Task.FromResult(Rows.FirstOrDefault(r => r.Country == country && r.RegistrationNumber == number && r.Id != except)?.Id);

        public Task<Guid?> FindByTaxNumberAsync(string country, string number, Guid? except, CancellationToken cancellationToken)
            => Task.FromResult(Rows.FirstOrDefault(r => r.Country == country && r.TaxNumber == number && r.Id != except)?.Id);

        public Task<Guid?> FindByTaxKeyAsync(string taxKey, Guid? except, CancellationToken cancellationToken)
            => Task.FromResult(Rows.Where(r => r.TaxKey == taxKey && r.Id != except).OrderBy(static r => r.TaxClaim == null).ThenBy(static r => r.CreatedAt).FirstOrDefault()?.Id);

        public Task<bool> IsTaxClaimedAsync(string taxKey, Guid except, CancellationToken cancellationToken)
            => Task.FromResult(Rows.Any(r => r.TaxClaim == taxKey && r.Id != except));

        public Task<Guid?> FindByVatKeyAsync(string valueKey, Guid except, CancellationToken cancellationToken)
            => Task.FromResult(Rows.Where(r => r.Id != except && r.Numbers.Any(n => n.Type == CompanyNumberTypes.Vat && n.ValueKey == valueKey)).Select(static r => (Guid?)r.Id).FirstOrDefault());

        public Task<Guid?> FindByNumberAsync(string uniqueScope, string valueKey, Guid exceptNumberId, CancellationToken cancellationToken)
            => Task.FromResult(Rows.Where(r => r.Numbers.Any(n => n.Id != exceptNumberId && n.UniqueScope == uniqueScope && n.ValueKey == valueKey)).Select(static r => (Guid?)r.Id).FirstOrDefault());

        public void AddNumber(CompanyNumber number)
        {
            // Tracked through the company's collection, as in the real store.
        }

        public void RemoveNumber(CompanyNumber number)
        {
        }

        public Task<Guid?> FindByPersonAsync(Guid personId, Guid? except, CancellationToken cancellationToken)
            => Task.FromResult(Rows.FirstOrDefault(r => r.PersonId == personId && r.Id != except)?.Id);

        public Task<CompanyPage> ListAsync(int limit, CompanyPosition? after, bool includeDeactivated, CancellationToken cancellationToken, bool duplicateTaxNumber = false, string? search = null)
            => Task.FromResult(new CompanyPage([.. Rows.Where(r => includeDeactivated || r.IsActive).OrderByDescending(static r => r.CreatedAt).Take(limit)], Rows.Count > limit));

        public Task<int> CountAsync(bool includeDeactivated, CancellationToken cancellationToken, bool duplicateTaxNumber = false, string? search = null) => Task.FromResult(Rows.Count(r => includeDeactivated || r.IsActive));

        public void Add(Company company) => Rows.Add(company);

        public void AddAddress(CompanyAddress address)
        {
            // Tracked through the company's collection, as in the real store.
        }

        public void RemoveAddress(CompanyAddress address)
        {
        }
    }

    private sealed class CountingUnit : IUnitOfWork
    {
        public int Commits { get; private set; }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            Commits++;
            return Task.CompletedTask;
        }
    }

    private sealed class Ids : IIdGenerator
    {
        public Guid NewId() => Guid.CreateVersion7();
    }

    private sealed class RecordingOutbox : IOutbox
    {
        public List<string> Types { get; } = [];

        public IReadOnlyList<EventEnvelope> Pending => [];

        public void Add(EventEnvelope envelope)
        {
        }

        public EventEnvelope Publish<TData>(string type, TData data, string? subject = null)
            where TData : notnull
        {
            Types.Add(type);
            return null!;
        }

        public void Clear() => Types.Clear();
    }

    internal sealed class LinkGuard(bool allowed = true) : IPersonLinkGuard
    {
        public Task RequireAsync(CancellationToken cancellationToken) => allowed ? Task.CompletedTask : throw EolentException.Forbidden();
    }

    private static (CompanyService Service, MemoryStore Store, CountingUnit Unit, RecordingOutbox Outbox) Create(PersonServiceTests.MemoryPeople? people = null, bool mayReadPeople = true)
    {
        var store = new MemoryStore();
        var unit = new CountingUnit();
        var outbox = new RecordingOutbox();
        return (new CompanyService(store, unit, new Ids(), TimeProvider.System, outbox, people ?? new PersonServiceTests.MemoryPeople(), new LinkGuard(mayReadPeople)), store, unit, outbox);
    }

    private static CreateAddress Address(bool primary = false, string city = "Brno") => new(AddressTypes.Postal, "Main street 1", null, city, "60200", null, "cz", primary);

    private static MergePatch Patch(string json, params string[] names)
        => MergePatch.Read(JsonDocument.Parse(json).RootElement, names.Length == 0 ? CompanyDraft.PatchNames : names, names.Contains("isPrimary") ? AddressDraft.PatchBooleans : null);

    private static async Task<EolentValidationException> RefusedAsync(Func<Task> action) => await Assert.ThrowsAsync<EolentValidationException>(action);

    [Fact]
    [Trait("requirement", "C1")]
    public async Task A_company_with_only_a_name_and_a_kind_is_stored_committed_once_and_announced()
    {
        var (service, store, unit, outbox) = Create();
        var created = await service.CreateAsync(new CreateCompany("  Acme  ", CompanyKinds.LegalEntity), CancellationToken.None);
        Assert.Equal("Acme", Assert.Single(store.Rows).Name);
        Assert.Equal(created.Id, store.Rows[0].Id);
        Assert.Equal(PartyStatuses.Active, created.Status);
        Assert.Equal(1, unit.Commits);
        Assert.Equal(["parties.company.created"], outbox.Types);
    }

    [Theory]
    [Trait("requirement", "C1")]
    [InlineData("", "legalEntity")]
    [InlineData("   ", "legalEntity")]
    [InlineData("Acme", "")]
    [InlineData("Acme", "partnership")]
    public async Task A_company_without_a_name_or_with_a_wrong_kind_is_refused_and_nothing_is_stored(string name, string kind)
    {
        var (service, store, unit, _) = Create();
        await RefusedAsync(() => service.CreateAsync(new CreateCompany(name, kind), CancellationToken.None));
        Assert.Empty(store.Rows);
        Assert.Equal(0, unit.Commits);
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task The_fields_are_normalised_and_checked()
    {
        var (service, _, _, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity, "123 456-78", "cz 123/456", " cz ", " Info@Acme.EXAMPLE ", " ", "cs-CZ", "note"), CancellationToken.None);
        Assert.Equal("12345678", company.RegistrationNumber);
        Assert.Equal("CZ123456", company.TaxNumber);
        Assert.Equal("CZ", company.Country);
        Assert.Equal("info@acme.example", company.Email);
        Assert.Null(company.Phone);
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, Email: "no-at-sign"), CancellationToken.None));
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, Note: new string('x', 2001)), CancellationToken.None));
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, Country: "CZE"), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task Trade_name_tax_regime_and_state_registration_are_free_text_that_can_be_changed_and_cleared()
    {
        var (service, _, _, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity, TradeName: " Acme Tools ", TaxRegime: "simplified", StateRegistration: " 12.345 "), CancellationToken.None);
        Assert.Equal(("Acme Tools", "simplified", "12.345"), (company.TradeName, company.TaxRegime, company.StateRegistration));
        var other = await service.CreateAsync(new CreateCompany("Other", CompanyKinds.LegalEntity, StateRegistration: "12.345"), CancellationToken.None);
        Assert.Equal("12.345", other.StateRegistration);
        await service.UpdateAsync(company, Patch("""{ "tradeName": "Tools", "taxRegime": null }"""), CancellationToken.None);
        Assert.Equal(("Tools", (string?)null, "12.345"), (company.TradeName, company.TaxRegime, company.StateRegistration));
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, TradeName: new string('x', 256)), CancellationToken.None));
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, TaxRegime: new string('x', 51)), CancellationToken.None));
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, StateRegistration: new string('x', 51)), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C3")]
    public async Task A_number_needs_a_country()
    {
        var (service, _, _, _) = Create();
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, "123"), CancellationToken.None));
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("X", CompanyKinds.LegalEntity, TaxNumber: "123"), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task A_patch_changes_what_it_names_clears_what_is_null_and_leaves_the_rest()
    {
        var (service, _, _, outbox) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity, Phone: "123", Note: "keep"), CancellationToken.None);
        await service.UpdateAsync(company, Patch("""{ "name": "Acme Ltd", "phone": null }"""), CancellationToken.None);
        Assert.Equal("Acme Ltd", company.Name);
        Assert.Null(company.Phone);
        Assert.Equal("keep", company.Note);
        Assert.Contains("parties.company.updated", outbox.Types);
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task A_patch_with_a_value_of_the_wrong_type_or_an_empty_name_is_refused()
    {
        var (service, _, _, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        await RefusedAsync(() => service.UpdateAsync(company, Patch("""{ "name": 5 }"""), CancellationToken.None));
        await RefusedAsync(() => service.UpdateAsync(company, Patch("""{ "name": null }"""), CancellationToken.None));
        Assert.Equal("Acme", company.Name);
    }

    [Fact]
    [Trait("requirement", "C3")]
    public async Task A_second_company_with_the_same_number_in_the_same_country_is_refused_with_the_id_of_the_first()
    {
        var (service, _, _, _) = Create();
        var first = await service.CreateAsync(new CreateCompany("One", CompanyKinds.LegalEntity, "123 456", "CZ99", "CZ"), CancellationToken.None);
        var byRegistration = await RefusedAsync(() => service.CreateAsync(new CreateCompany("Two", CompanyKinds.LegalEntity, "123456", null, "CZ"), CancellationToken.None));
        var item = Assert.Single(byRegistration.Items);
        Assert.Equal("Parties.Company.RegistrationNumberExists", item.Code);
        Assert.Equal(first.Id, item.Arguments!["existingId"]);
        var byTax = await RefusedAsync(() => service.CreateAsync(new CreateCompany("Three", CompanyKinds.LegalEntity, null, "cz-99", "CZ"), CancellationToken.None));
        Assert.Equal("Parties.Company.TaxNumberExists", Assert.Single(byTax.Items).Code);
    }

    [Fact]
    [Trait("requirement", "C3")]
    public async Task The_same_number_in_another_country_and_companies_without_numbers_are_allowed()
    {
        var (service, store, _, _) = Create();
        await service.CreateAsync(new CreateCompany("One", CompanyKinds.LegalEntity, "123456", null, "CZ"), CancellationToken.None);
        await service.CreateAsync(new CreateCompany("Two", CompanyKinds.LegalEntity, "123456", null, "SK"), CancellationToken.None);
        await service.CreateAsync(new CreateCompany("Three", CompanyKinds.LegalEntity), CancellationToken.None);
        await service.CreateAsync(new CreateCompany("Four", CompanyKinds.LegalEntity), CancellationToken.None);
        Assert.Equal(4, store.Rows.Count);
    }

    [Fact]
    [Trait("requirement", "C3")]
    public async Task A_change_that_makes_a_number_collide_is_refused_and_a_change_that_keeps_it_is_not()
    {
        var (service, _, _, _) = Create();
        await service.CreateAsync(new CreateCompany("One", CompanyKinds.LegalEntity, "111", null, "CZ"), CancellationToken.None);
        var two = await service.CreateAsync(new CreateCompany("Two", CompanyKinds.LegalEntity, "222", null, "CZ"), CancellationToken.None);
        await RefusedAsync(() => service.UpdateAsync(two, Patch("""{ "registrationNumber": "111" }"""), CancellationToken.None));
        await service.UpdateAsync(two, Patch("""{ "name": "Two Ltd" }"""), CancellationToken.None);
        Assert.Equal("Two Ltd", two.Name);
    }

    [Theory]
    [Trait("requirement", "C6")]
    [InlineData("CZ", "12345678", "CZ12345678")]
    [InlineData("CZ", "CZ12345678", "CZ12345678")]
    [InlineData("SK", "CZ12345678", "CZ12345678")]
    [InlineData("GR", "123456789", "EL123456789")]
    [InlineData("GR", "EL123456789", "EL123456789")]
    [InlineData("GR", "GR123456789", "ELGR123456789")]
    [InlineData("GB", "123456789", "GB123456789")]
    [InlineData("GB", "GB123456789", "GB123456789")]
    [InlineData("GB", "XI123456789", "XI123456789")]
    [InlineData("ES", "ESX1234567R", "ESX1234567R")]
    [InlineData("ES", "X1234567R", "ESX1234567R")]
    [InlineData("NL", "NL123456789B01", "NL123456789B01")]
    [InlineData("CZ", "SKABC", "CZSKABC")]
    [InlineData("CH", "123", "CH123")]
    public void The_comparison_form_of_a_tax_number_starts_with_the_prefix_of_a_country(string country, string number, string expected)
        => Assert.Equal(expected, PartyText.TaxKey(country, number));

    [Fact]
    [Trait("requirement", "C6")]
    public async Task One_tax_number_is_held_once_with_or_without_its_prefix_and_stored_as_it_was_typed()
    {
        var (service, _, _, _) = Create();
        var first = await service.CreateAsync(new CreateCompany("One", CompanyKinds.LegalEntity, null, "12345678", "CZ"), CancellationToken.None);
        Assert.Equal("12345678", first.TaxNumber);
        Assert.Equal("CZ12345678", first.TaxClaim);
        foreach (var (country, number) in new[] { ("CZ", "CZ12345678"), ("SK", "CZ 123 456 78") })
        {
            var refused = await RefusedAsync(() => service.CreateAsync(new CreateCompany("Two", CompanyKinds.LegalEntity, null, number, country), CancellationToken.None));
            var item = Assert.Single(refused.Items);
            Assert.Equal("Parties.Company.TaxNumberExists", item.Code);
            Assert.Equal(first.Id, item.Arguments!["existingId"]);
        }

        var other = await service.CreateAsync(new CreateCompany("Other", CompanyKinds.LegalEntity, null, "12345678", "SK"), CancellationToken.None);
        await RefusedAsync(() => service.UpdateAsync(other, Patch("""{ "country": "CZ" }"""), CancellationToken.None));
        await RefusedAsync(() => service.UpdateAsync(other, Patch("""{ "taxNumber": "CZ12345678" }"""), CancellationToken.None));
        Assert.Equal("SK12345678", other.TaxClaim);

        // The holder writes its own number with the prefix; a number given up is free again.
        await service.UpdateAsync(first, Patch("""{ "taxNumber": "CZ12345678" }"""), CancellationToken.None);
        Assert.Equal(("CZ12345678", "CZ12345678"), (first.TaxNumber, first.TaxClaim));
        await service.UpdateAsync(first, Patch("""{ "taxNumber": null }"""), CancellationToken.None);
        Assert.Null(first.TaxClaim);
        await service.UpdateAsync(other, Patch("""{ "country": "CZ" }"""), CancellationToken.None);
        Assert.Equal("CZ12345678", other.TaxClaim);
    }

    [Fact]
    [Trait("requirement", "C6")]
    public async Task A_duplicate_from_before_the_rule_can_be_changed_in_every_other_field_and_takes_the_number_when_the_holder_gives_it_up()
    {
        var (service, store, _, _) = Create();
        var holder = await service.CreateAsync(new CreateCompany("Holder", CompanyKinds.LegalEntity, null, "12345678", "CZ"), CancellationToken.None);
        var duplicate = new Company { Id = Guid.CreateVersion7(), Name = "Duplicate", Kind = CompanyKinds.LegalEntity, TaxNumber = "CZ12345678", Country = "CZ", TaxKey = "CZ12345678", CreatedAt = DateTimeOffset.UtcNow };
        store.Rows.Add(duplicate);

        await service.UpdateAsync(duplicate, Patch("""{ "name": "Still a duplicate", "registrationNumber": "99" }"""), CancellationToken.None);
        Assert.Null(duplicate.TaxClaim);
        await RefusedAsync(() => service.UpdateAsync(duplicate, Patch("""{ "country": "SK" }"""), CancellationToken.None));
        await RefusedAsync(() => service.UpdateAsync(duplicate, Patch("""{ "taxNumber": "12345678" }"""), CancellationToken.None));

        // The holder may write its own number in another spelling (without the prefix it is not the duplicate's).
        await service.UpdateAsync(holder, Patch("""{ "taxNumber": "12345678" }"""), CancellationToken.None);
        Assert.Equal("CZ12345678", holder.TaxClaim);

        await service.UpdateAsync(holder, Patch("""{ "taxNumber": null }"""), CancellationToken.None);
        Assert.Null(duplicate.TaxClaim);
        await service.UpdateAsync(duplicate, Patch("""{ "note": "saved" }"""), CancellationToken.None);
        Assert.Equal("CZ12345678", duplicate.TaxClaim);
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("Late", CompanyKinds.LegalEntity, null, "12345678", "CZ"), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C2")]
    public async Task The_first_address_is_primary_and_a_later_one_only_when_asked_and_then_it_replaces_the_primary()
    {
        var (service, _, _, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        var first = await service.AddAddressAsync(company, Address(), CancellationToken.None);
        var second = await service.AddAddressAsync(company, Address(city: "Praha"), CancellationToken.None);
        Assert.True(first.IsPrimary);
        Assert.False(second.IsPrimary);
        Assert.Equal("CZ", second.Country);
        var third = await service.AddAddressAsync(company, Address(primary: true, city: "Ostrava"), CancellationToken.None);
        Assert.Equal([third.Id], company.Addresses.Where(static a => a.IsPrimary).Select(static a => a.Id));
        Assert.False(first.IsPrimary);
    }

    [Fact]
    [Trait("requirement", "C2")]
    public async Task Moving_the_primary_flag_saves_the_old_primary_first()
    {
        var (service, _, unit, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        await service.AddAddressAsync(company, Address(), CancellationToken.None);
        var second = await service.AddAddressAsync(company, Address(city: "Praha"), CancellationToken.None);
        var before = unit.Commits;
        await service.UpdateAddressAsync(company, second.Id, Patch("""{ "isPrimary": true }""", "isPrimary"), CancellationToken.None);
        Assert.True(second.IsPrimary);
        Assert.Single(company.Addresses, static a => a.IsPrimary);
        Assert.Equal(before + 2, unit.Commits);
    }

    [Fact]
    [Trait("requirement", "C2")]
    public async Task The_primary_flag_cannot_be_cleared_and_removing_the_primary_promotes_another()
    {
        var (service, _, _, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        var first = await service.AddAddressAsync(company, Address(), CancellationToken.None);
        var second = await service.AddAddressAsync(company, Address(city: "Praha"), CancellationToken.None);
        await RefusedAsync(() => service.UpdateAddressAsync(company, first.Id, Patch("""{ "isPrimary": false }""", "isPrimary"), CancellationToken.None));
        await service.RemoveAddressAsync(company, first.Id, CancellationToken.None);
        Assert.Equal([second.Id], company.Addresses.Select(static a => a.Id));
        Assert.True(second.IsPrimary);
        await service.RemoveAddressAsync(company, second.Id, CancellationToken.None);
        Assert.Empty(company.Addresses);
        await Assert.ThrowsAsync<EolentException>(() => service.RemoveAddressAsync(company, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C2")]
    public async Task An_address_needs_a_type_a_street_a_city_and_a_country()
    {
        var (service, _, _, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        await RefusedAsync(() => service.AddAddressAsync(company, new CreateAddress("home", "x", null, "y", null, null, "CZ"), CancellationToken.None));
        await RefusedAsync(() => service.AddAddressAsync(company, new CreateAddress(AddressTypes.Postal, "", null, "y", null, null, "CZ"), CancellationToken.None));
        await RefusedAsync(() => service.AddAddressAsync(company, new CreateAddress(AddressTypes.Postal, "x", null, "", null, null, "CZ"), CancellationToken.None));
        await RefusedAsync(() => service.AddAddressAsync(company, new CreateAddress(AddressTypes.Postal, "x", null, "y", null, null, "CZE"), CancellationToken.None));
        Assert.Empty(company.Addresses);
    }

    [Fact]
    [Trait("requirement", "D1")]
    public async Task A_company_is_deactivated_and_reactivated_and_stays_resolvable_by_id()
    {
        var (service, _, _, outbox) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        await service.DeactivateAsync(company, CancellationToken.None);
        Assert.Equal(PartyStatuses.Deactivated, company.Status);
        var info = await service.GetAsync(company.Id, CancellationToken.None);
        Assert.Equal(PartyStatuses.Deactivated, info!.Status);
        Assert.False(info.IsErased);
        await service.ReactivateAsync(company, CancellationToken.None);
        Assert.True(company.IsActive);
        Assert.Equal(["parties.company.created", "parties.company.deactivated", "parties.company.reactivated"], outbox.Types);
    }

    [Fact]
    [Trait("requirement", "D1")]
    public async Task Deactivating_twice_changes_nothing_and_an_erased_company_cannot_come_back()
    {
        var (service, _, unit, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        await service.DeactivateAsync(company, CancellationToken.None);
        var commits = unit.Commits;
        await service.DeactivateAsync(company, CancellationToken.None);
        Assert.Equal(commits, unit.Commits);
        company.ErasedAt = DateTimeOffset.UtcNow;
        await RefusedAsync(() => service.ReactivateAsync(company, CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "D3")]
    public async Task An_erased_company_and_its_addresses_cannot_be_changed()
    {
        var (service, _, unit, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        var address = await service.AddAddressAsync(company, Address(), CancellationToken.None);
        company.ErasedAt = DateTimeOffset.UtcNow;
        var commits = unit.Commits;
        Assert.Equal("Parties.Company.Erased", (await RefusedAsync(() => service.UpdateAsync(company, Patch("""{ "name": "Other" }"""), CancellationToken.None))).Items[0].Code);
        await RefusedAsync(() => service.AddAddressAsync(company, Address(city: "Praha"), CancellationToken.None));
        await RefusedAsync(() => service.UpdateAddressAsync(company, address.Id, Patch("""{ "city": "Praha" }"""), CancellationToken.None));
        await RefusedAsync(() => service.RemoveAddressAsync(company, address.Id, CancellationToken.None));
        Assert.Equal("Acme", company.Name);
        Assert.Single(company.Addresses);
        Assert.Equal(commits, unit.Commits);
    }

    [Fact]
    [Trait("requirement", "K1")]
    [Trait("requirement", "K2")]
    [Trait("requirement", "K4")]
    public async Task The_lookup_finds_by_id_by_many_ids_and_by_text_with_the_state_and_the_addresses_and_never_the_legacy_id()
    {
        var (service, store, _, _) = Create();
        var alpha = await service.CreateAsync(new CreateCompany("Alpha", CompanyKinds.LegalEntity, "1", null, "CZ"), CancellationToken.None);
        alpha.LegacyId = "erp:1";
        var beta = await service.CreateAsync(new CreateCompany("Beta", CompanyKinds.NaturalPerson), CancellationToken.None);
        await service.AddAddressAsync(alpha, Address(), CancellationToken.None);
        await service.AddAddressAsync(alpha, Address(city: "Praha"), CancellationToken.None);
        await service.DeactivateAsync(beta, CancellationToken.None);

        var info = await service.GetAsync(alpha.Id, CancellationToken.None);
        Assert.Equal("Brno", info!.PrimaryAddress!.City);
        Assert.Equal("Praha", Assert.Single(info.OtherAddresses).City);
        Assert.Equal("1", info.RegistrationNumber);
        Assert.DoesNotContain("erp:1", System.Text.Json.JsonSerializer.Serialize(info), StringComparison.Ordinal);
        Assert.Null(await service.GetAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(2, (await service.GetManyAsync([alpha.Id, beta.Id, Guid.NewGuid()], CancellationToken.None)).Count);
        Assert.Equal(["Alpha"], (await service.SearchAsync("A", 10, false, CancellationToken.None)).Select(static c => c.Name));
        Assert.Equal(["Alpha", "Beta"], (await service.SearchAsync(string.Empty, 10, true, CancellationToken.None)).Select(static c => c.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2, store.Rows.Count);
    }

    [Fact]
    [Trait("requirement", "K1")]
    public async Task The_lookup_refuses_an_unbounded_request()
    {
        var (service, _, _, _) = Create();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GetManyAsync([.. Enumerable.Range(0, 201).Select(static _ => Guid.NewGuid())], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SearchAsync("x", 201, false, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.SearchAsync("x", 0, false, CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C1")]
    public async Task A_company_that_does_not_exist_is_not_found()
    {
        var (service, _, _, _) = Create();
        await Assert.ThrowsAsync<EolentException>(() => service.GetRequiredAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    [Trait("requirement", "C4")]
    public async Task A_company_of_kind_natural_person_is_linked_to_a_person_and_a_person_has_one_company()
    {
        var people = new PersonServiceTests.MemoryPeople();
        var person = new Person { Id = Guid.CreateVersion7(), FirstName = "Jan", LastName = "Nowak" };
        people.Rows.Add(person);
        var (service, _, _, _) = Create(people);
        var one = await service.CreateAsync(new CreateCompany("Jan Nowak", CompanyKinds.NaturalPerson), CancellationToken.None);
        var two = await service.CreateAsync(new CreateCompany("Jan Nowak sole trader", CompanyKinds.NaturalPerson), CancellationToken.None);
        await service.UpdateAsync(one, Patch($$"""{ "personId": "{{person.Id}}" }"""), CancellationToken.None);
        Assert.Equal(person.Id, one.PersonId);
        var refused = await RefusedAsync(() => service.UpdateAsync(two, Patch($$"""{ "personId": "{{person.Id}}" }"""), CancellationToken.None));
        Assert.Equal("Parties.Company.PersonAlreadyLinked", Assert.Single(refused.Items).Code);
        await service.UpdateAsync(one, Patch("""{ "personId": null }"""), CancellationToken.None);
        Assert.Null(one.PersonId);
    }

    [Fact]
    [Trait("requirement", "C4")]
    public async Task A_legal_entity_cannot_be_linked_and_the_person_must_exist_and_not_be_erased()
    {
        var people = new PersonServiceTests.MemoryPeople();
        var erased = new Person { Id = Guid.CreateVersion7(), FirstName = "X", LastName = "Y", ErasedAt = DateTimeOffset.UtcNow };
        people.Rows.Add(erased);
        var (service, _, _, _) = Create(people);
        var legal = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        var natural = await service.CreateAsync(new CreateCompany("Jan", CompanyKinds.NaturalPerson), CancellationToken.None);
        await RefusedAsync(() => service.UpdateAsync(legal, Patch($$"""{ "personId": "{{erased.Id}}" }"""), CancellationToken.None));
        await RefusedAsync(() => service.UpdateAsync(natural, Patch($$"""{ "personId": "{{Guid.NewGuid()}}" }"""), CancellationToken.None));
        await RefusedAsync(() => service.UpdateAsync(natural, Patch($$"""{ "personId": "{{erased.Id}}" }"""), CancellationToken.None));
        await RefusedAsync(() => service.UpdateAsync(natural, Patch("""{ "personId": "not-an-id" }"""), CancellationToken.None));
        var deactivated = new Person { Id = Guid.CreateVersion7(), FirstName = "A", LastName = "B", Status = PartyStatuses.Deactivated };
        people.Rows.Add(deactivated);
        var refused = await RefusedAsync(() => service.UpdateAsync(natural, Patch($$"""{ "personId": "{{deactivated.Id}}" }"""), CancellationToken.None));
        Assert.Equal("Parties.Company.PersonNotActive", Assert.Single(refused.Items).Code);
    }

    [Fact]
    [Trait("requirement", "C8")]
    public async Task A_company_has_further_numbers_one_per_type_and_country_and_any_number_of_others()
    {
        var (service, _, _, outbox) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        var vat = await service.AddNumberAsync(company, new CreateCompanyNumber("vat", " sk 123-456 ", "sk"), CancellationToken.None);
        Assert.Equal(("SK123456", "SK123456", "SK"), (vat.Value, vat.ValueKey, vat.Country));
        await service.AddNumberAsync(company, new CreateCompanyNumber("vat", "123", "DE"), CancellationToken.None);
        await service.AddNumberAsync(company, new CreateCompanyNumber("lei", "5299 00T8 BM49 AURSDO55"), CancellationToken.None);
        await service.AddNumberAsync(company, new CreateCompanyNumber("other", "7", "CZ", "Licence"), CancellationToken.None);
        await service.AddNumberAsync(company, new CreateCompanyNumber("other", "7", "CZ", "Licence"), CancellationToken.None);
        Assert.Equal("Parties.Company.NumberTypeExists", Assert.Single((await RefusedAsync(() => service.AddNumberAsync(company, new CreateCompanyNumber("vat", "999", "SK"), CancellationToken.None))).Items).Code);
        await RefusedAsync(() => service.AddNumberAsync(company, new CreateCompanyNumber("lei", "OTHERLEI"), CancellationToken.None));
        Assert.Equal(5, company.Numbers.Count);
        Assert.Equal(6, outbox.Types.Count(static t => t == "parties.company.updated") + 1);

        await service.UpdateNumberAsync(company, vat.Id, Patch("""{ "value": "SK999" }""", [.. CompanyNumberDraft.PatchNames]), CancellationToken.None);
        Assert.Equal("SK999", vat.Value);
        await RefusedAsync(() => service.UpdateNumberAsync(company, vat.Id, Patch("""{ "country": "DE" }""", [.. CompanyNumberDraft.PatchNames]), CancellationToken.None));
        Assert.Equal("SK", vat.Country);
        await service.RemoveNumberAsync(company, vat.Id, CancellationToken.None);
        Assert.Equal(4, (await service.GetAsync(company.Id, CancellationToken.None))!.Numbers.Count);
        await Assert.ThrowsAsync<EolentException>(() => service.RemoveNumberAsync(company, vat.Id, CancellationToken.None));
    }

    [Theory]
    [Trait("requirement", "C8")]
    [InlineData("iban", "1", "CZ", null)]
    [InlineData("tax", "", "CZ", null)]
    [InlineData("tax", "1", null, null)]
    [InlineData("tax", "1", "CZE", null)]
    [InlineData("lei", "1", "CZ", null)]
    [InlineData("eori", "1", "CZ", "a label")]
    public async Task A_further_number_has_a_known_type_a_value_and_a_country_where_one_issues_it_and_a_label_only_for_other(string type, string value, string? country, string? label)
    {
        var (service, _, _, _) = Create();
        var company = await service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity), CancellationToken.None);
        await RefusedAsync(() => service.AddNumberAsync(company, new CreateCompanyNumber(type, value, country, label), CancellationToken.None));
        Assert.Empty(company.Numbers);
    }

    [Fact]
    [Trait("requirement", "C8")]
    [Trait("requirement", "C6")]
    public async Task A_type_country_and_value_is_once_per_tenant_and_a_vat_number_is_compared_with_every_tax_number()
    {
        var (service, _, _, _) = Create();
        var one = await service.CreateAsync(new CreateCompany("One", CompanyKinds.LegalEntity, null, "12345678", "CZ"), CancellationToken.None);
        var two = await service.CreateAsync(new CreateCompany("Two", CompanyKinds.LegalEntity), CancellationToken.None);
        await service.AddNumberAsync(one, new CreateCompanyNumber("eori", "E1", "CZ"), CancellationToken.None);
        await service.AddNumberAsync(one, new CreateCompanyNumber("vat", "55", "SK"), CancellationToken.None);
        async Task<(string, object?)> RefusalAsync(Func<Task> action)
        {
            var item = Assert.Single((await RefusedAsync(action)).Items);
            return (item.Code, item.Arguments!["existingId"]);
        }

        Assert.Equal(("Parties.Company.NumberExists", one.Id), await RefusalAsync(() => service.AddNumberAsync(two, new CreateCompanyNumber("eori", "E1", "CZ"), CancellationToken.None)));
        await service.AddNumberAsync(two, new CreateCompanyNumber("eori", "E1", "SK"), CancellationToken.None);
        Assert.Equal(("Parties.Company.TaxNumberExists", one.Id), await RefusalAsync(() => service.AddNumberAsync(two, new CreateCompanyNumber("vat", "CZ12345678", "DE"), CancellationToken.None)));
        Assert.Equal(("Parties.Company.NumberExists", one.Id), await RefusalAsync(() => service.AddNumberAsync(two, new CreateCompanyNumber("vat", "SK55", "SK"), CancellationToken.None)));
        Assert.Equal(("Parties.Company.TaxNumberExists", one.Id), await RefusalAsync(() => service.CreateAsync(new CreateCompany("Three", CompanyKinds.LegalEntity, null, "SK55", "SK"), CancellationToken.None)));
    }

    [Fact]
    [Trait("requirement", "C7")]
    public async Task A_company_of_a_natural_person_is_created_with_its_person_and_refused_as_a_change_is()
    {
        var people = new PersonServiceTests.MemoryPeople();
        var active = new Person { Id = Guid.CreateVersion7(), FirstName = "Jan", LastName = "Nowak" };
        var deactivated = new Person { Id = Guid.CreateVersion7(), FirstName = "A", LastName = "B", Status = PartyStatuses.Deactivated };
        var erased = new Person { Id = Guid.CreateVersion7(), FirstName = "X", LastName = "Y", ErasedAt = DateTimeOffset.UtcNow };
        people.Rows.AddRange([active, deactivated, erased]);
        var (service, store, _, _) = Create(people);
        async Task<string> CodeAsync(string kind, Guid person)
            => Assert.Single((await RefusedAsync(() => service.CreateAsync(new CreateCompany("Jan", kind, PersonId: person), CancellationToken.None))).Items).Code;

        Assert.Equal("Parties.Company.PersonNotFound", await CodeAsync(CompanyKinds.NaturalPerson, Guid.NewGuid()));
        Assert.Equal("Parties.Company.PersonNotFound", await CodeAsync(CompanyKinds.NaturalPerson, erased.Id));
        Assert.Equal("Parties.Company.PersonNotActive", await CodeAsync(CompanyKinds.NaturalPerson, deactivated.Id));
        await RefusedAsync(() => service.CreateAsync(new CreateCompany("Acme", CompanyKinds.LegalEntity, PersonId: active.Id), CancellationToken.None));
        Assert.Empty(store.Rows);

        var created = await service.CreateAsync(new CreateCompany("Jan Nowak", CompanyKinds.NaturalPerson, PersonId: active.Id), CancellationToken.None);
        Assert.Equal(active.Id, created.PersonId);
        Assert.Equal("Parties.Company.PersonAlreadyLinked", await CodeAsync(CompanyKinds.NaturalPerson, active.Id));
    }

    [Fact]
    [Trait("requirement", "C7")]
    public async Task Linking_needs_the_permission_to_read_people_and_removing_the_link_does_not()
    {
        var people = new PersonServiceTests.MemoryPeople();
        var person = new Person { Id = Guid.CreateVersion7(), FirstName = "Jan", LastName = "Nowak" };
        people.Rows.Add(person);
        var (service, store, _, _) = Create(people, mayReadPeople: false);
        await Assert.ThrowsAsync<EolentException>(() => service.CreateAsync(new CreateCompany("Jan", CompanyKinds.NaturalPerson, PersonId: person.Id), CancellationToken.None));
        Assert.Empty(store.Rows);
        var company = await service.CreateAsync(new CreateCompany("Jan", CompanyKinds.NaturalPerson), CancellationToken.None);
        await Assert.ThrowsAsync<EolentException>(() => service.UpdateAsync(company, Patch($$"""{ "personId": "{{person.Id}}" }"""), CancellationToken.None));
        company.PersonId = person.Id;
        await service.UpdateAsync(company, Patch("""{ "personId": null }"""), CancellationToken.None);
        Assert.Null(company.PersonId);
    }

    [Fact]
    [Trait("requirement", "K6")]
    public async Task A_company_created_with_a_chosen_id_is_returned_unchanged_on_a_repeat_and_announced_once()
    {
        var (service, store, _, outbox) = Create();
        var id = Guid.CreateVersion7();
        var first = await service.CreateWithIdAsync(id, new CreateCompany("Acme", "legalEntity", "123", Country: "cz"), CancellationToken.None);
        Assert.Equal(id, first.Id);

        var again = await service.CreateWithIdAsync(id, new CreateCompany("Another", "legalEntity", "999", Country: "cz"), CancellationToken.None);
        Assert.Same(first, again);
        Assert.Equal("Acme", again.Name);
        Assert.Single(store.Rows);
        Assert.Equal(["parties.company.created"], outbox.Types);
    }
}
