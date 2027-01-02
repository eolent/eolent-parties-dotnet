using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.AspNetCore;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Validation;
using Eolent.Parties.Application;
using Eolent.Parties.Domain;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Eolent.Parties.Api;

/// <summary>
/// The import of companies and of people (hub spec/import.md, ADR 0041). The kernel does the work; this says what a row is: the body of the ordinary create, made by the ordinary use case, so every rule of a
/// create holds for every row, also between two rows of one request. A create takes one address, so a row can say that one; further addresses, further numbers and memberships are not properties of a create.
/// </summary>
internal static class PartiesImports
{
    // A company is named by its registration number in its country (PRD C3): a row without both has no key. A tax number is not a key; a clash on it is an error of the row (C6).
    private static readonly ImportAction<CreateCompany> Companies = new()
    {
        Module = PartiesEndpoints.Module,
        Entity = "Company",
        CollectionPath = "/api/v1/companies",
        OperationPrefix = "partiesCompanies",
        ImportPermission = "Parties.Companies.Import",
        CreatePermission = "Parties.Companies.Create",
        Validate = static request => new CompanyDraftValidator().Validate(CompanyDraft.From(request)).ThrowIfInvalid(),
        Create = static async (services, request, cancellationToken) => (await services.GetRequiredService<CompanyService>().CreateAsync(request, cancellationToken).ConfigureAwait(false)).Id,
        Key = new()
        {
            Property = "registrationNumber",
            Of = static request => RegistrationKey(request),
            Find = static async (services, request, cancellationToken) => RegistrationKey(request) is var (country, number)
                ? await services.GetRequiredService<ICompanyStore>().FindByRegistrationNumberAsync(country, number, null, cancellationToken).ConfigureAwait(false)
                : null,
        },

        // The person of a self-employed company (C7), named by the e-mail address.
        References = [new ImportReference { IdProperty = "personId", Find = FindPeopleAsync }],
    };

    // A person is named by the e-mail address, unique in the tenant: a row without one has no key.
    private static readonly ImportAction<CreatePerson> People = new()
    {
        Module = PartiesEndpoints.Module,
        Entity = "Person",
        CollectionPath = "/api/v1/people",
        OperationPrefix = "partiesPeople",
        ImportPermission = "Parties.People.Import",
        CreatePermission = "Parties.People.Create",
        Validate = static request => new PersonDraftValidator().Validate(PersonDraft.From(request)).ThrowIfInvalid(),
        Create = static async (services, request, cancellationToken) => (await services.GetRequiredService<PersonService>().CreateAsync(request, cancellationToken).ConfigureAwait(false)).Id,
        Key = new()
        {
            Property = "email",
            Of = static request => PartyText.Email(request.Email),
            Find = static async (services, request, cancellationToken) => PartyText.Email(request.Email) is { } email
                ? await services.GetRequiredService<IPersonStore>().FindByEmailAsync(email, null, cancellationToken).ConfigureAwait(false)
                : null,
        },
    };

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapImport(Companies);
        endpoints.MapImport(People);
    }

    // As the create stores the two, or null when one is missing.
    private static (string Country, string Number)? RegistrationKey(CreateCompany request)
        => PartyText.Clean(request.Country) is { } country && PartyText.Number(request.RegistrationNumber) is { } number ? (country.ToUpperInvariant(), number) : null;

    // Only people the caller can see are matched (spec/import.md section 4): without Parties.People.Read nobody is, so an import does not tell whether an address is known.
    private static async Task<System.Collections.Generic.IReadOnlyList<ImportMatch>> FindPeopleAsync(IServiceProvider services, System.Collections.Generic.IReadOnlyList<string> emails, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<ICallerAccessor>().Current is not { } caller
            || !await services.GetRequiredService<IPermissionChecker>().HasAsync(caller, CallerPersonLinkGuard.Permission, cancellationToken).ConfigureAwait(false))
        {
            return [];
        }

        var found = await services.GetRequiredService<IPersonStore>().FindByEmailsAsync(emails, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(static p => new ImportMatch(p.Email, p.Id))];
    }
}
