using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Parties.Contracts;
using Eolent.Parties.Domain;

namespace Eolent.Parties.Application;

/// <summary>Creates parties for other modules (PRD K5, K6): the same use cases as the HTTP operations, idempotent by an id the caller chooses.</summary>
public sealed class PartyWriter : IPartyWriter
{
    private readonly PersonService _people;
    private readonly CompanyService _companies;
    private readonly MembershipService _memberships;
    private readonly RelationshipNameService _names;
    private readonly IRelationshipNameStore _nameStore;

    /// <summary>Creates the writer.</summary>
    public PartyWriter(PersonService people, CompanyService companies, MembershipService memberships, RelationshipNameService names, IRelationshipNameStore nameStore)
    {
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(companies);
        ArgumentNullException.ThrowIfNull(memberships);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(nameStore);
        _people = people;
        _companies = companies;
        _memberships = memberships;
        _names = names;
        _nameStore = nameStore;
    }

    /// <inheritdoc />
    public async Task<PersonInfo> CreatePersonAsync(Guid id, NewPerson person, CancellationToken cancellationToken)
    {
        RefuseNil(id);
        ArgumentNullException.ThrowIfNull(person);
        var created = await _people.CreateWithIdAsync(id, new CreatePerson(person.FirstName, person.LastName, person.Title, person.Email, person.Phone, person.Language, person.Note, person.ConfirmDistinct), cancellationToken).ConfigureAwait(false);
        return PersonService.Info(created);
    }

    /// <inheritdoc />
    public async Task<CompanyInfo> CreateCompanyAsync(Guid id, NewCompany company, CancellationToken cancellationToken)
    {
        RefuseNil(id);
        ArgumentNullException.ThrowIfNull(company);
        var created = await _companies.CreateWithIdAsync(id, new CreateCompany(company.Name, company.Kind, company.RegistrationNumber, company.TaxNumber, company.Country, company.Email, company.Phone, company.Language, company.Note, company.PersonId, company.TradeName, company.TaxRegime, company.StateRegistration), cancellationToken).ConfigureAwait(false);
        return CompanyService.Info(created);
    }

    /// <inheritdoc />
    public async Task<MembershipInfo> CreateMembershipAsync(Guid id, NewMembership membership, CancellationToken cancellationToken)
    {
        RefuseNil(id);
        ArgumentNullException.ThrowIfNull(membership);

        // A repeat is a pure read (K6): it never looks at the arguments or seeds anything, and reports the code that is stored.
        if (await _memberships.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return await InfoAsync(existing, cancellationToken).ConfigureAwait(false);
        }

        // The starting set of names is seeded before the code is looked up (a new tenant has none); the seeding is itself repeatable.
        await _names.EnsureStartingSetAsync(cancellationToken).ConfigureAwait(false);
        var nameId = await _nameStore.FindByCodeAsync(membership.RelationshipCode ?? string.Empty, cancellationToken).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Parties.Membership.RelationshipNameNotFound", "/relationshipCode")]);
        var request = new CreateMembership(membership.CompanyId, membership.PersonId, nameId, membership.ValidFrom, membership.Position, membership.ValidTo, membership.ReportsToMembershipId);
        var created = await _memberships.CreateWithIdAsync(id, request, cancellationToken).ConfigureAwait(false);
        return await InfoAsync(created, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MembershipInfo> InfoAsync(Membership membership, CancellationToken cancellationToken)
    {
        var name = await _nameStore.GetAsync(membership.RelationshipNameId, cancellationToken).ConfigureAwait(false);
        return new MembershipInfo(membership.Id, membership.CompanyId, membership.PersonId, name?.Code ?? string.Empty, membership.Position, membership.ValidFrom, membership.ValidTo, membership.ReportsToMembershipId);
    }

    private static void RefuseNil(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new EolentValidationException([new ValidationItem("Parties.Writer.IdRequired", "/id")]);
        }
    }
}
