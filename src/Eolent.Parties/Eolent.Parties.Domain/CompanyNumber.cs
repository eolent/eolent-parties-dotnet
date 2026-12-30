using System;
using System.Collections.Generic;
using Eolent.Kernel.Tenants;

namespace Eolent.Parties.Domain;

/// <summary>The types of a further number of a company (PRD C8).</summary>
public static class CompanyNumberTypes
{
    /// <summary>A VAT registration in another country; compared with every tax number (C6).</summary>
    public const string Vat = "vat";

    /// <summary>A domestic tax number that is not the VAT number.</summary>
    public const string Tax = "tax";

    /// <summary>The EORI number.</summary>
    public const string Eori = "eori";

    /// <summary>The Legal Entity Identifier; it has no country.</summary>
    public const string Lei = "lei";

    /// <summary>The Global Location Number; it has no country.</summary>
    public const string Gln = "gln";

    /// <summary>A data box.</summary>
    public const string DataBox = "dataBox";

    /// <summary>Anything else, named by its label. A company may have several, and they are not unique.</summary>
    public const string Other = "other";

    /// <summary>All types.</summary>
    public static IReadOnlyList<string> All { get; } = [Vat, Tax, Eori, Lei, Gln, DataBox, Other];

    /// <summary>Whether a number of this type is issued by a country.</summary>
    public static bool HasCountry(string? type) => type is not (Lei or Gln);
}

/// <summary>A further registration number of a company (PRD C8), besides its registration number and its tax number.</summary>
public sealed class CompanyNumber : ITenantScoped
{
    /// <summary>The identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>The company.</summary>
    public Guid CompanyId { get; set; }

    /// <summary>See <see cref="CompanyNumberTypes"/>.</summary>
    public string Type { get; set; } = CompanyNumberTypes.Other;

    /// <summary>The number, stored without spaces and separators (<see cref="PartyText.Number"/>).</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>The comparison form: the value, or for <see cref="CompanyNumberTypes.Vat"/> the comparison form of a tax number (C6). Internal.</summary>
    public string ValueKey { get; set; } = string.Empty;

    /// <summary>The country, ISO 3166-1 alpha-2; null for the types that have none.</summary>
    public string? Country { get; set; }

    /// <summary>What an <see cref="CompanyNumberTypes.Other"/> number is called.</summary>
    public string? Label { get; set; }

    /// <summary>
    /// The type and the country as one text, and null for <see cref="CompanyNumberTypes.Other"/>: what the unique indexes are built on. A null is in no conflict with another null there
    /// (PostgreSQL treats them as different, and the SQL Server provider filters them out of the index),
    /// so the rule would not hold for a number without a country if the index used the country column.
    /// </summary>
    public string? UniqueScope { get; set; }

    /// <summary>When the number was added.</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
