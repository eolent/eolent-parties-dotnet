using System;

namespace Eolent.Parties.Application;

/// <summary>A company of the old system as a load writes it (hub PRD G4). The address, when any part of it is given, becomes the primary registered office.</summary>
public sealed record LoadCompany(
    string? Name, string? Kind = null, string? RegistrationNumber = null, string? TaxNumber = null, string? Country = null, string? Email = null, string? Phone = null, string? Language = null, string? Note = null,
    Guid? PersonId = null, string? AddressLine1 = null, string? AddressLine2 = null, string? AddressCity = null, string? AddressPostalCode = null, string? AddressRegion = null, string? AddressCountry = null,
    bool Deactivated = false, DateTimeOffset? CreatedAt = null, string? TradeName = null, string? TaxRegime = null, string? StateRegistration = null);

/// <summary>A further address of a loaded company.</summary>
public sealed record LoadAddress(
    Guid? CompanyId, string? Line1, string? City, string? Country, string? Type = null, string? Line2 = null, string? PostalCode = null, string? Region = null, bool IsPrimary = false, DateTimeOffset? CreatedAt = null);

/// <summary>A person of the old system.</summary>
public sealed record LoadPerson(
    string? FirstName, string? LastName, string? Title = null, string? Email = null, string? Phone = null, string? Language = null, string? Note = null, bool Deactivated = false, DateTimeOffset? CreatedAt = null);

/// <summary>A relationship name of the old system that is not in the starting set, with its display name in one language.</summary>
public sealed record LoadRelationshipName(string? Code, string? Text, string? Language = null, bool Deactivated = false, DateTimeOffset? CreatedAt = null);

/// <summary>
/// A membership of the old system. The relationship name is <see cref="RelationshipNameId"/> (a loaded one) or <see cref="RelationshipCode"/> (one the tenant has, such as one of the starting set).
/// </summary>
public sealed record LoadMembership(
    Guid? CompanyId, Guid? PersonId, DateOnly? ValidFrom, Guid? RelationshipNameId = null, string? RelationshipCode = null, string? Position = null, DateOnly? ValidTo = null, Guid? ReportsToMembershipId = null,
    DateTimeOffset? CreatedAt = null);
