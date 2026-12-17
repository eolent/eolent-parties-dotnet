using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Parties.Contracts;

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
        var created = await _companies.CreateWithIdAsync(id, new CreateCompany(company.Name, company.Kind, company.RegistrationNumber, company.TaxNumber, company.Country, company.Email, company.Phone, company.Language, company.Note), cancellationToken).ConfigureAwait(false);
        return CompanyService.Info(created);
    }

    /// <inheritdoc />
    public async Task<MembershipInfo> CreateMembershipAsync(Guid id, NewMembership membership, CancellationToken cancellationToken)
    {
        RefuseNil(id);
        ArgumentNullException.ThrowIfNull(membership);
        await _names.EnsureStartingSetAsync(cancellationToken).ConfigureAwait(false);
        var nameId = await _nameStore.FindByCodeAsync(membership.RelationshipCode ?? string.Empty, cancellationToken).ConfigureAwait(false)
            ?? throw new EolentValidationException([new ValidationItem("Parties.Membership.RelationshipNameNotFound", "relationshipCode")]);
        var request = new CreateMembership(membership.CompanyId, membership.PersonId, nameId, membership.ValidFrom, membership.Position, membership.ValidTo, membership.ReportsToMembershipId);
        var created = await _memberships.CreateWithIdAsync(id, request, cancellationToken).ConfigureAwait(false);
        return new MembershipInfo(created.Id, created.CompanyId, created.PersonId, membership.RelationshipCode ?? string.Empty, created.Position, created.ValidFrom, created.ValidTo, created.ReportsToMembershipId);
    }

    private static void RefuseNil(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new EolentValidationException([new ValidationItem("Parties.Writer.IdRequired", "id")]);
        }
    }
}
