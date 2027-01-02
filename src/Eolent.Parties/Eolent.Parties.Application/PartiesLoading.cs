using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Loading;
using Eolent.Kernel.Persistence;
using Eolent.Kernel.Validation;
using Eolent.Parties.Domain;

namespace Eolent.Parties.Application;

/// <summary>
/// The loading operations of the module (hub spec/load.md section 5): they write the records of an old system as they are. A rule that the database does not enforce is marked instead of refused; a value that cannot be
/// stored is refused; a legacy identifier that was erased stays erased. They run only inside a load, so no event leaves the process and no HTTP route reaches them.
/// </summary>
public sealed class PartiesLoading
{
    /// <summary>The rules a company may be loaded against.</summary>
    public static IReadOnlyList<string> CompanyMarks { get; } = ["Parties.Company.TaxNumberExists", "Parties.Company.PersonNotActive", "Eolent.Validation.Invalid", "Eolent.Validation.Required"];

    /// <summary>The rules a person may be loaded against.</summary>
    public static IReadOnlyList<string> PersonMarks { get; } = ["Parties.Person.NameExists", "Eolent.Validation.Invalid"];

    /// <summary>The rules a membership may be loaded against.</summary>
    public static IReadOnlyList<string> MembershipMarks { get; } =
    [
        "Parties.Membership.CompanyNotActive", "Parties.Membership.PersonNotActive", "Parties.Membership.RelationshipNameNotActive", "Parties.Membership.Overlaps", "Parties.Membership.NamesakeHoldsTheRole",
        "Parties.Membership.ManagerNotInCompany", "Parties.Membership.ReportsToItsSubordinate",
    ];

    private const int LegacyIdLength = 100;

    private readonly ICompanyStore _companies;
    private readonly IPersonStore _people;
    private readonly IRelationshipNameStore _names;
    private readonly IMembershipStore _memberships;
    private readonly RelationshipNameService _nameService;
    private readonly IErasureStore _erasure;
    private readonly ILegacyKeyHasher _hasher;
    private readonly ILegacyStore _legacy;
    private readonly IIdGenerator _ids;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _time;

    /// <summary>Creates the loading operations.</summary>
    public PartiesLoading(
        ICompanyStore companies, IPersonStore people, IRelationshipNameStore names, IMembershipStore memberships, RelationshipNameService nameService, IErasureStore erasure, ILegacyKeyHasher hasher,
        ILegacyStore legacy, IIdGenerator ids, IUnitOfWork unit, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(companies);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(memberships);
        ArgumentNullException.ThrowIfNull(nameService);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(hasher);
        ArgumentNullException.ThrowIfNull(legacy);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(time);
        _companies = companies;
        _people = people;
        _names = names;
        _memberships = memberships;
        _nameService = nameService;
        _erasure = erasure;
        _hasher = hasher;
        _legacy = legacy;
        _ids = ids;
        _unit = unit;
        _time = time;
    }

    /// <summary>Loads a company.</summary>
    public async Task<Guid> CreateCompanyAsync(LoadCompany request, string legacyId, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mark);
        await CheckLegacyIdAsync(LegacyEntityTypes.Company, legacyId, cancellationToken).ConfigureAwait(false);
        var id = _ids.NewId();
        var now = _time.GetUtcNow();
        var company = new Company { Id = id, CreatedAt = request.CreatedAt?.ToUniversalTime() ?? now, UpdatedAt = now, LegacyId = legacyId };
        var address = await ApplyCompanyAsync(company, request, mark, cancellationToken).ConfigureAwait(false);
        _companies.Add(company);
        if (address is not null)
        {
            var added = new CompanyAddress { Id = _ids.NewId(), CompanyId = id, CreatedAt = company.CreatedAt };
            address.ApplyTo(added);
            added.SetPrimary(true);
            company.Addresses.Add(added);
            _companies.AddAddress(added);
        }

        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>Changes a loaded company to what the old row says now. The address is left as it is: it is a record of its own after the first load.</summary>
    public async Task UpdateCompanyAsync(Guid id, LoadCompany request, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mark);
        LoadScopeRequired();
        var company = await _companies.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (company.IsErased)
        {
            throw Refused("Parties.Company.Erased", "status");
        }

        await ApplyCompanyAsync(company, request, mark, cancellationToken).ConfigureAwait(false);
        company.UpdatedAt = _time.GetUtcNow();
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads a further address of a company.</summary>
    public async Task<Guid> CreateAddressAsync(LoadAddress request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        LoadScopeRequired();
        var company = request.CompanyId is { } companyId ? await _companies.GetAsync(companyId, cancellationToken).ConfigureAwait(false) : null;
        if (company is null || company.IsErased)
        {
            throw Refused(company is null ? "Parties.Membership.CompanyNotFound" : "Parties.Company.Erased", "companyId");
        }

        var draft = new AddressDraft { Type = request.Type ?? AddressTypes.Other, Line1 = request.Line1, Line2 = request.Line2, City = request.City, PostalCode = request.PostalCode, Region = request.Region, Country = request.Country };
        new AddressDraftValidator().Validate(draft).ThrowIfInvalid();
        var now = _time.GetUtcNow();
        var address = new CompanyAddress { Id = _ids.NewId(), CompanyId = company.Id, CreatedAt = request.CreatedAt?.ToUniversalTime() ?? now };
        draft.ApplyTo(address);
        if (request.IsPrimary && company.PrimaryAddress is { } current)
        {
            current.SetPrimary(false);
            await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        address.SetPrimary(request.IsPrimary || company.Addresses.Count == 0);
        company.Addresses.Add(address);
        _companies.AddAddress(address);
        company.UpdatedAt = now;
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return address.Id;
    }

    /// <summary>Loads a person. A namesake is marked, not refused.</summary>
    public async Task<Guid> CreatePersonAsync(LoadPerson request, string legacyId, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mark);
        await CheckLegacyIdAsync(LegacyEntityTypes.Person, legacyId, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var person = new Person { Id = _ids.NewId(), CreatedAt = request.CreatedAt?.ToUniversalTime() ?? now, UpdatedAt = now, LegacyId = legacyId };
        await ApplyPersonAsync(person, request, mark, cancellationToken).ConfigureAwait(false);
        _people.Add(person);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return person.Id;
    }

    /// <summary>Changes a loaded person to what the old row says now.</summary>
    public async Task UpdatePersonAsync(Guid id, LoadPerson request, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mark);
        LoadScopeRequired();
        var person = await _people.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        if (person.IsErased)
        {
            throw Refused("Parties.Person.Erased", "status");
        }

        await ApplyPersonAsync(person, request, mark, cancellationToken).ConfigureAwait(false);
        person.UpdatedAt = _time.GetUtcNow();
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads a relationship name that the tenant does not have.</summary>
    public async Task<Guid> CreateRelationshipNameAsync(LoadRelationshipName request, string legacyId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await CheckLegacyIdAsync(LegacyEntityTypes.RelationshipName, legacyId, cancellationToken).ConfigureAwait(false);
        // The id of the record is the first one asked for: the starting set of a new tenant takes its ids after it.
        var id = _ids.NewId();
        await _nameService.EnsureStartingSetAsync(cancellationToken).ConfigureAwait(false);
        var create = new CreateRelationshipName(request.Code?.Trim(), request.Text is null ? null : new Dictionary<string, string> { [request.Language ?? "en"] = request.Text });
        new CreateRelationshipNameValidator().Validate(create).ThrowIfInvalid();
        if (await _names.FindByCodeAsync(create.Code!, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Refused("Parties.RelationshipName.CodeExists", "code");
        }

        var now = _time.GetUtcNow();
        var name = new RelationshipName { Id = id, Code = create.Code!, IsActive = !request.Deactivated, CreatedAt = request.CreatedAt?.ToUniversalTime() ?? now, UpdatedAt = now, LegacyId = legacyId };
        foreach (var (language, text) in create.Texts!)
        {
            name.Texts.Add(new RelationshipNameText { RelationshipNameId = id, Language = language.Trim().ToLowerInvariant(), Text = text.Trim() });
        }

        _names.Add(name);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>Loads a membership; an old state that the module would not accept today is marked.</summary>
    public async Task<Guid> CreateMembershipAsync(LoadMembership request, string legacyId, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mark);
        await CheckLegacyIdAsync(LegacyEntityTypes.Membership, legacyId, cancellationToken).ConfigureAwait(false);
        var id = _ids.NewId();
        await _nameService.EnsureStartingSetAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var membership = new Membership { Id = id, CreatedAt = request.CreatedAt?.ToUniversalTime() ?? now, UpdatedAt = now, LegacyId = legacyId };
        await ApplyMembershipAsync(membership, request, mark, cancellationToken).ConfigureAwait(false);
        _memberships.Add(membership);
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>Changes a loaded membership to what the old row says now; also how a manager is set in the second pass of a load.</summary>
    public async Task UpdateMembershipAsync(Guid id, LoadMembership request, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(mark);
        LoadScopeRequired();
        var membership = await _memberships.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound();
        await ApplyMembershipAsync(membership, request, mark, cancellationToken).ConfigureAwait(false);
        membership.UpdatedAt = _time.GetUtcNow();
        await _unit.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static EolentValidationException Refused(string code, string field) => new([new ValidationItem(code, "/" + field)]);

    private static void LoadScopeRequired()
    {
        if (!LoadScope.IsActive)
        {
            throw new InvalidOperationException("A loading operation runs only inside a load (hub spec/load.md section 2).");
        }
    }

    private async Task CheckLegacyIdAsync(string entityType, string legacyId, CancellationToken cancellationToken)
    {
        LoadScopeRequired();
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyId);
        if (legacyId.Length > LegacyIdLength)
        {
            throw Refused("Eolent.Validation.TooLong", "legacyId");
        }

        if (await _erasure.HasTombstoneAsync(entityType, _hasher.Hash(entityType, legacyId), cancellationToken).ConfigureAwait(false))
        {
            throw Refused("Parties.Legacy.Erased", "legacyId");
        }

        if (await _legacy.FindAsync(entityType, legacyId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Refused("Parties.Legacy.InUse", "legacyId");
        }
    }

    // Returns the address of the request, checked, for a create.
    private async Task<AddressDraft?> ApplyCompanyAsync(Company company, LoadCompany request, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        // A country alone, as one column often serves the company and its address, is no address.
        var hasAddress = new[] { request.AddressLine1, request.AddressLine2, request.AddressCity, request.AddressPostalCode, request.AddressRegion }.Any(static part => !string.IsNullOrWhiteSpace(part));
        var draft = CompanyDraft.From(new CreateCompany(
            request.Name, request.Kind ?? CompanyKinds.LegalEntity, request.RegistrationNumber, request.TaxNumber, request.Country, request.Email, request.Phone, request.Language, request.Note, request.PersonId,
            request.AddressLine1, request.AddressLine2, request.AddressCity, request.AddressPostalCode, request.AddressRegion, hasAddress ? request.AddressCountry : null,
            TradeName: request.TradeName, TaxRegime: request.TaxRegime, StateRegistration: request.StateRegistration));

        // What is doubtful but can be stored is taken out of the copy that the ordinary rules judge, and marked.
        var doubtful = new List<(string Code, string Field)>();
        var judged = CompanyDraft.From(new CreateCompany(draft.Name, draft.Kind, draft.RegistrationNumber, draft.TaxNumber, draft.Country, draft.Email, draft.Phone, draft.Language, draft.Note, request.PersonId, TradeName: draft.TradeName, TaxRegime: draft.TaxRegime, StateRegistration: draft.StateRegistration));
        judged.Address = draft.Address;
        if (draft.Email is { } email && !email.Contains('@', StringComparison.Ordinal))
        {
            judged.Email = null;
            doubtful.Add(("Eolent.Validation.Invalid", "email"));
        }

        if (draft.PersonId is not null && draft.Kind != CompanyKinds.NaturalPerson)
        {
            judged.PersonId = null;
            doubtful.Add(("Eolent.Validation.Invalid", "personId"));
        }

        if (string.IsNullOrWhiteSpace(draft.Country) && (PartyText.Number(draft.RegistrationNumber) ?? PartyText.Number(draft.TaxNumber)) is not null)
        {
            // Only the rule that asks for the country: a stand-in lets the other rules judge the rest.
            judged.Country = "ZZ";
            doubtful.Add(("Eolent.Validation.Required", "country"));
        }

        new CompanyDraftValidator().Validate(judged).ThrowIfInvalid();
        draft.ApplyTo(company);
        company.Status = request.Deactivated ? PartyStatuses.Deactivated : PartyStatuses.Active;

        if (company.Country is not null && company.RegistrationNumber is not null
            && await _companies.FindByRegistrationNumberAsync(company.Country, company.RegistrationNumber, company.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Refused("Parties.Company.RegistrationNumberExists", "registrationNumber");
        }

        if (company.Country is not null && company.TaxNumber is not null && await _companies.FindByTaxNumberAsync(company.Country, company.TaxNumber, company.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Refused("Parties.Company.TaxNumberExists", "taxNumber");
        }

        company.TaxClaim = company.TaxKey;
        if (company.TaxKey is { } key && (await _companies.FindByTaxKeyAsync(key, company.Id, cancellationToken).ConfigureAwait(false)
            ?? await _companies.FindByVatKeyAsync(key, company.Id, cancellationToken).ConfigureAwait(false)) is not null)
        {
            // The same number written another way: both companies stay, one of them does not claim it.
            company.TaxClaim = null;
            doubtful.Add(("Parties.Company.TaxNumberExists", "taxNumber"));
        }

        if (company.PersonId is { } linked)
        {
            var person = await _people.GetAsync(linked, cancellationToken).ConfigureAwait(false);
            if (person is null || person.IsErased)
            {
                throw Refused("Parties.Company.PersonNotFound", "personId");
            }

            if (await _companies.FindByPersonAsync(linked, company.Id, cancellationToken).ConfigureAwait(false) is not null)
            {
                throw Refused("Parties.Company.PersonAlreadyLinked", "personId");
            }

            if (!person.IsActive)
            {
                doubtful.Add(("Parties.Company.PersonNotActive", "personId"));
            }
        }

        foreach (var (code, field) in doubtful)
        {
            mark(code, field);
        }

        return draft.Address;
    }

    private async Task ApplyPersonAsync(Person person, LoadPerson request, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        var draft = PersonDraft.From(new CreatePerson(request.FirstName, request.LastName, request.Title, request.Email, request.Phone, request.Language, request.Note));
        var doubtful = draft.Email is { } email && !email.Contains('@', StringComparison.Ordinal);
        var judged = PersonDraft.From(new CreatePerson(draft.FirstName, draft.LastName, draft.Title, doubtful ? null : draft.Email, draft.Phone, draft.Language, draft.Note));
        new PersonDraftValidator().Validate(judged).ThrowIfInvalid();
        draft.ApplyTo(person);
        person.Status = request.Deactivated ? PartyStatuses.Deactivated : PartyStatuses.Active;
        if (person.Email is not null && await _people.FindByEmailAsync(person.Email, person.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw Refused("Parties.Person.EmailExists", "email");
        }

        if (doubtful)
        {
            mark("Eolent.Validation.Invalid", "email");
        }

        if ((await _people.FindNamesakesAsync(person.NameKey, person.Id, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            mark("Parties.Person.NameExists", "lastName");
        }
    }

    private async Task ApplyMembershipAsync(Membership membership, LoadMembership request, Action<string, string?> mark, CancellationToken cancellationToken)
    {
        var name = request.RelationshipNameId is { } nameId
            ? await _names.GetAsync(nameId, cancellationToken).ConfigureAwait(false)
            : request.RelationshipCode is { } code && await _names.FindByCodeAsync(code.Trim(), cancellationToken).ConfigureAwait(false) is { } byCode
                ? await _names.GetAsync(byCode, cancellationToken).ConfigureAwait(false)
                : null;
        if (name is null)
        {
            throw Refused("Parties.Membership.RelationshipNameNotFound", "relationshipNameId");
        }

        var create = new CreateMembership(request.CompanyId, request.PersonId, name.Id, request.ValidFrom, request.Position, request.ValidTo, request.ReportsToMembershipId);
        new CreateMembershipValidator().Validate(create).ThrowIfInvalid();
        var company = await _companies.GetAsync(create.CompanyId!.Value, cancellationToken).ConfigureAwait(false) ?? throw Refused("Parties.Membership.CompanyNotFound", "companyId");
        var person = await _people.GetAsync(create.PersonId!.Value, cancellationToken).ConfigureAwait(false) ?? throw Refused("Parties.Membership.PersonNotFound", "personId");
        if (person.IsErased && PartyText.Clean(request.Position) is not null)
        {
            throw Refused("Parties.Person.Erased", "position");
        }

        (membership.CompanyId, membership.PersonId, membership.RelationshipNameId) = (company.Id, person.Id, name.Id);
        (membership.Position, membership.ValidFrom, membership.ValidTo) = (PartyText.Clean(request.Position), create.ValidFrom!.Value, create.ValidTo);
        if (!company.IsActive)
        {
            mark("Parties.Membership.CompanyNotActive", "companyId");
        }

        if (!person.IsActive)
        {
            mark("Parties.Membership.PersonNotActive", "personId");
        }

        if (!name.IsActive)
        {
            mark("Parties.Membership.RelationshipNameNotActive", "relationshipNameId");
        }

        if (await _memberships.FindOverlappingAsync(company.Id, person.Id, name.Id, membership.ValidFrom, membership.ValidTo, membership.Id, cancellationToken).ConfigureAwait(false) is not null)
        {
            mark("Parties.Membership.Overlaps", "validFrom");
        }
        else
        {
            var namesakes = await _memberships.FindNamesakeOverlapsAsync(company.Id, name.Id, person.NameKey, person.Id, membership.ValidFrom, membership.ValidTo, membership.Id, cancellationToken).ConfigureAwait(false);
            var distinct = await _people.GetDistinctIdsAsync(person.Id, cancellationToken).ConfigureAwait(false);
            if (namesakes.Any(m => !distinct.Contains(m.PersonId)))
            {
                mark("Parties.Membership.NamesakeHoldsTheRole", "personId");
            }
        }

        if (request.ReportsToMembershipId is { } manager)
        {
            var all = (await _memberships.ListForCompanyAsync(company.Id, cancellationToken).ConfigureAwait(false)).ToDictionary(static m => m.Id);
            if (manager == membership.Id || !all.ContainsKey(manager))
            {
                if (await _memberships.GetAsync(manager, cancellationToken).ConfigureAwait(false) is null || manager == membership.Id)
                {
                    throw Refused("Parties.Membership.ManagerNotInCompany", "reportsToMembershipId");
                }

                mark("Parties.Membership.ManagerNotInCompany", "reportsToMembershipId");
            }
            else
            {
                var seen = new HashSet<Guid>();
                for (Guid? up = manager; up is { } above && seen.Add(above); up = all.TryGetValue(above, out var row) ? row.ReportsToMembershipId : null)
                {
                    if (above == membership.Id)
                    {
                        mark("Parties.Membership.ReportsToItsSubordinate", "reportsToMembershipId");
                        break;
                    }
                }
            }
        }

        membership.ReportsToMembershipId = request.ReportsToMembershipId;
    }
}
