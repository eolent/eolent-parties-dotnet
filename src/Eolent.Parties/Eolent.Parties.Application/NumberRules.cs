using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Eolent.Parties.Domain;
using FluentValidation;

namespace Eolent.Parties.Application;

/// <summary>What a client sends to add a further number to a company (C8).</summary>
/// <param name="Type">The type: <c>vat</c>, <c>tax</c>, <c>eori</c>, <c>lei</c>, <c>gln</c>, <c>dataBox</c> or <c>other</c>.</param>
/// <param name="Value">The number.</param>
/// <param name="Country">The country, ISO 3166-1 alpha-2: required, except for <c>lei</c> and <c>gln</c>, which have none.</param>
/// <param name="Label">What the number is called, only for <c>other</c>.</param>
public sealed record CreateCompanyNumber(string? Type, string? Value, string? Country = null, string? Label = null);

/// <summary>The properties of a further number that a client can set, before and after a change.</summary>
public sealed class CompanyNumberDraft
{
    /// <summary>The names a patch of a number may carry.</summary>
    public static IReadOnlyList<string> PatchNames { get; } = ["type", "value", "country", "label"];

    /// <summary>The type.</summary>
    public string? Type { get; set; }

    /// <summary>The number as given.</summary>
    public string? Value { get; set; }

    /// <summary>The country as given.</summary>
    public string? Country { get; set; }

    /// <summary>The label as given.</summary>
    public string? Label { get; set; }

    /// <summary>The draft of a creation request.</summary>
    public static CompanyNumberDraft From(CreateCompanyNumber request)
    {
        System.ArgumentNullException.ThrowIfNull(request);
        return new CompanyNumberDraft { Type = request.Type, Value = request.Value, Country = request.Country, Label = request.Label };
    }

    /// <summary>The draft of a stored number with a patch applied.</summary>
    public static CompanyNumberDraft From(CompanyNumber number, MergePatch patch)
    {
        System.ArgumentNullException.ThrowIfNull(number);
        System.ArgumentNullException.ThrowIfNull(patch);
        return new CompanyNumberDraft
        {
            Type = patch.Apply("type", number.Type),
            Value = patch.Apply("value", number.Value),
            Country = patch.Apply("country", number.Country),
            Label = patch.Apply("label", number.Label),
        };
    }

    /// <summary>Writes the normalised values and the keys into a number.</summary>
    public void ApplyTo(CompanyNumber number)
    {
        System.ArgumentNullException.ThrowIfNull(number);
        number.Type = Type!;
        number.Value = PartyText.Number(Value)!;
        number.Country = PartyText.Clean(Country)?.ToUpperInvariant();
        number.Label = PartyText.Clean(Label);
        number.ValueKey = number.Type == CompanyNumberTypes.Vat ? PartyText.TaxKey(number.Country, number.Value)! : number.Value;
        number.UniqueScope = number.Type == CompanyNumberTypes.Other ? null : number.Type + ":" + number.Country;
    }
}

/// <summary>The rules of a further number (C8).</summary>
public sealed partial class CompanyNumberDraftValidator : AbstractValidator<CompanyNumberDraft>
{
    /// <summary>Creates the validator.</summary>
    public CompanyNumberDraftValidator()
    {
        RuleFor(static n => n.Type).NotEmpty().Must(static t => t is not null && CompanyNumberTypes.All.Contains(t)).WithMessage("type is not one of the number types");
        RuleFor(static n => PartyText.Number(n.Value)).NotEmpty().MaximumLength(50).OverridePropertyName("value");
        RuleFor(static n => n.Country).Must(static c => c is null || CountryCode().IsMatch(c.Trim())).WithMessage("country is an ISO 3166-1 alpha-2 code");
        RuleFor(static n => n.Country).NotEmpty().When(static n => CompanyNumberTypes.HasCountry(n.Type)).WithMessage("country is required for this type");
        RuleFor(static n => n.Country).Empty().When(static n => !CompanyNumberTypes.HasCountry(n.Type)).WithMessage("lei and gln have no country");
        RuleFor(static n => n.Label).MaximumLength(100);
        RuleFor(static n => n.Label).Empty().When(static n => n.Type != CompanyNumberTypes.Other).WithMessage("only a number of type other has a label");
    }

    [GeneratedRegex("^[A-Za-z]{2}$")]
    private static partial Regex CountryCode();
}
