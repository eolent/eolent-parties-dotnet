using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Eolent.Parties.Domain;

/// <summary>The kinds of company (C1).</summary>
public static class CompanyKinds
{
    /// <summary>An organisation with its own registration.</summary>
    public const string LegalEntity = "legalEntity";

    /// <summary>A real person who acts as a legal entity: a sole trader, or a private customer who is invoiced.</summary>
    public const string NaturalPerson = "naturalPerson";

    /// <summary>All kinds.</summary>
    public static IReadOnlyList<string> All { get; } = [LegalEntity, NaturalPerson];
}

/// <summary>The states of a company or a person (PRD section 5). Erasure is a state of its own: <c>ErasedAt</c> is set and the status is <see cref="Deactivated"/>.</summary>
public static class PartyStatuses
{
    /// <summary>In use.</summary>
    public const string Active = "active";

    /// <summary>Kept and resolvable by id, but not chosen for a new reference (D1).</summary>
    public const string Deactivated = "deactivated";
}

/// <summary>The types of address (C2).</summary>
public static class AddressTypes
{
    /// <summary>The registered office.</summary>
    public const string RegisteredOffice = "registeredOffice";

    /// <summary>A postal address.</summary>
    public const string Postal = "postal";

    /// <summary>A delivery address.</summary>
    public const string Delivery = "delivery";

    /// <summary>Anything else.</summary>
    public const string Other = "other";

    /// <summary>All types.</summary>
    public static IReadOnlyList<string> All { get; } = [RegisteredOffice, Postal, Delivery, Other];
}

/// <summary>How the module normalises text for comparison and storage (ERD section 2: the application computes the keys, so no rule depends on the collation of a database).</summary>
public static class PartyText
{
    /// <summary>A registration or tax number as it is stored and compared: letters and digits only, upper case. Null for text with none.</summary>
    public static string? Number(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var kept = new string([.. value.Where(char.IsLetterOrDigit).Select(static c => char.ToUpperInvariant(c))]);
        return kept.Length == 0 ? null : kept;
    }

    // The VAT prefixes of the member states of the European Union (the ISO code, except EL for Greece) and XI for Northern Ireland.
    private static readonly string[] VatPrefixes = ["AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "EL", "ES", "FI", "FR", "HR", "HU", "IE", "IT", "LT", "LU", "LV", "MT", "NL", "PL", "PT", "RO", "SE", "SI", "SK", "XI"];

    /// <summary>
    /// The comparison form of a tax (VAT) number (PRD C6): it always starts with the VAT prefix of a country. A number that already begins with the prefix of a member state of the European Union or <c>XI</c>,
    /// followed by something with a digit (or with <c>GB</c> for a company of the United Kingdom), is its own comparison form; every other one gets the prefix of the company's country in front.
    /// The number is never changed by this: it is only what two companies are compared by. Null without a number.
    /// </summary>
    public static string? TaxKey(string? country, string? number)
    {
        if (number is null)
        {
            return null;
        }

        var prefixed = number.Length > 2 && number.AsSpan(2).IndexOfAnyInRange('0', '9') >= 0
            && (VatPrefixes.Contains(number[..2], StringComparer.Ordinal) || (country == "GB" && number.StartsWith("GB", StringComparison.Ordinal)));
        return prefixed ? number : (country == "GR" ? "EL" : country) + number;
    }

    /// <summary>The comparison forms that a searched tax number may stand for, so that a search finds a number with and without its prefix (PRD C6, K1): the text itself, and the text behind each prefix.</summary>
    public static IReadOnlyList<string> TaxSearchKeys(string number)
    {
        ArgumentNullException.ThrowIfNull(number);
        return [number, .. VatPrefixes.Select(prefix => prefix + number), "GB" + number];
    }

    /// <summary>An e-mail address as it is stored and compared: trimmed and lower case. Null when empty.</summary>
    public static string? Email(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    /// <summary>Text with the empty string turned into null and the ends trimmed.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// A comparison key for a human name: lower case, accents removed, whitespace collapsed (P3, M2a). The words are sorted, so "Jan Nowak" and "Nowak Jan" have the same key.
    /// </summary>
    public static string NameKey(string? firstName, string? lastName)
    {
        var words = Plain((firstName ?? string.Empty) + " " + (lastName ?? string.Empty)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Order(StringComparer.Ordinal));
    }

    /// <summary>The text in lower case with its accents removed: what a name search compares.</summary>
    public static string Plain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}

/// <summary>The relationship names every tenant starts with (PRD R2).</summary>
public static class StartingRelationshipNames
{
    /// <summary>The codes and their English display names.</summary>
    public static IReadOnlyList<(string Code, string English)> All { get; } =
    [
        ("owner", "Owner"),
        ("director", "Director"),
        ("employee", "Employee"),
        ("contact", "Contact"),
        ("accountant", "Accountant"),
    ];
}

