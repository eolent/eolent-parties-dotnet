using System;
using System.Threading;
using System.Threading.Tasks;

namespace Eolent.Parties.Contracts;

/// <summary>The facts for a new person (PRD K5). The rules are those of the HTTP operation that creates a person.</summary>
/// <param name="FirstName">The first name.</param>
/// <param name="LastName">The last name.</param>
/// <param name="Title">The title.</param>
/// <param name="Email">The e-mail address.</param>
/// <param name="Phone">The phone number.</param>
/// <param name="Language">The preferred language, a BCP 47 tag.</param>
/// <param name="Note">A note.</param>
/// <param name="ConfirmDistinct">Confirms that a namesake is a different human; it works only when the current principal may confirm (P3).</param>
public sealed record NewPerson(string? FirstName, string? LastName, string? Title = null, string? Email = null, string? Phone = null, string? Language = null, string? Note = null, bool ConfirmDistinct = false);

/// <summary>The facts for a new company (PRD K5). The rules are those of the HTTP operation that creates a company.</summary>
/// <param name="Name">The name.</param>
/// <param name="Kind"><c>legalEntity</c> or <c>naturalPerson</c>.</param>
/// <param name="RegistrationNumber">The registration number.</param>
/// <param name="TaxNumber">The tax number.</param>
/// <param name="Country">The country, ISO 3166-1 alpha-2.</param>
/// <param name="Email">The general e-mail address.</param>
/// <param name="Phone">The phone number.</param>
/// <param name="Language">The preferred language, a BCP 47 tag.</param>
/// <param name="Note">A note.</param>
/// <param name="PersonId">The person who is the same human, only for the kind <c>naturalPerson</c> (C4, C7); it works only when the current principal holds <c>Parties.People.Read</c>.</param>
/// <param name="TradeName">The name the company does business under.</param>
/// <param name="TaxRegime">The tax regime, free text.</param>
/// <param name="StateRegistration">The state registration, free text.</param>
public sealed record NewCompany(string? Name, string? Kind, string? RegistrationNumber = null, string? TaxNumber = null, string? Country = null, string? Email = null, string? Phone = null, string? Language = null, string? Note = null, Guid? PersonId = null, string? TradeName = null, string? TaxRegime = null, string? StateRegistration = null);

/// <summary>The facts for a new membership (PRD K5). The rules are those of the HTTP operation that creates a membership.</summary>
/// <param name="CompanyId">The company.</param>
/// <param name="PersonId">The person.</param>
/// <param name="RelationshipCode">The code of the relationship name, for example <c>contact</c>.</param>
/// <param name="ValidFrom">The first day.</param>
/// <param name="Position">The position text.</param>
/// <param name="ValidTo">The last day, or null.</param>
/// <param name="ReportsToMembershipId">The membership this one reports to, or null.</param>
public sealed record NewMembership(Guid CompanyId, Guid PersonId, string RelationshipCode, DateOnly ValidFrom, string? Position = null, DateOnly? ValidTo = null, Guid? ReportsToMembershipId = null);

/// <summary>
/// What another module uses to create parties as part of its own work (PRD K5), for example the CRM converting a lead. Each create applies the rules of the HTTP operation of the same name, for the
/// current principal and tenant, and announces and audits the same way. The calling module checks its own permission first. Nothing here is reachable over HTTP.
/// <para>
/// A create is **idempotent by the id the caller chooses** (PRD K6): the caller derives the id from its own data, so a repeat after a crash finds the record. When the current tenant already has a
/// record of that kind with the id, it is returned unchanged and nothing is written, announced or audited, whatever the other arguments are. The nil id is refused.
/// </para>
/// <para>
/// Each create is its own unit of work and commits by itself (PRD K7): do not call it inside another unit of work, and finish a half-done sequence by repeating it.
/// </para>
/// </summary>
public interface IPartyWriter
{
    /// <summary>Creates a person with this id, or returns the one that has it.</summary>
    Task<PersonInfo> CreatePersonAsync(Guid id, NewPerson person, CancellationToken cancellationToken);

    /// <summary>Creates a company with this id, or returns the one that has it.</summary>
    Task<CompanyInfo> CreateCompanyAsync(Guid id, NewCompany company, CancellationToken cancellationToken);

    /// <summary>Creates a membership with this id, or returns the one that has it.</summary>
    Task<MembershipInfo> CreateMembershipAsync(Guid id, NewMembership membership, CancellationToken cancellationToken);
}
