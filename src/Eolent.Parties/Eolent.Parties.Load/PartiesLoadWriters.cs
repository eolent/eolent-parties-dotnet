using System;
using System.Collections.Generic;
using Eolent.Kernel.Load;
using Eolent.Parties.Application;
using Eolent.Parties.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Eolent.Parties.Load;

/// <summary>Registers, in a load program that has the Parties module, how its records are written.</summary>
public static class PartiesLoadWriters
{
    /// <summary>
    /// The writers of <c>Parties.Company</c>, <c>Parties.CompanyAddress</c>, <c>Parties.Person</c>, <c>Parties.RelationshipName</c> and <c>Parties.Membership</c>. Call it after <c>AddEolent</c> and <c>AddEolentLoad</c>, in a load program only.
    /// </summary>
    public static IServiceCollection AddPartiesLoadWriters(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // No permissions are set up in a load program: the guards of the module answer to the load.
        services.Replace(ServiceDescriptor.Scoped<IPersonLinkGuard, LoadPersonLinkGuard>());
        services.Replace(ServiceDescriptor.Scoped<IDistinctConfirmer, LoadDistinctConfirmer>());
        services.AddScoped<PartiesLoading>();
        services.AddEolentLoadWriter(new LoadWriter<LoadCompany>
        {
            Module = "parties",
            Entity = "Company",
            RecordType = typeof(Company),
            MayMark = PartiesLoading.CompanyMarks,
            // `load check` compares these in the form the module stores them.
            AsStored = new Dictionary<string, Func<string, string>>
            {
                ["registrationNumber"] = static value => PartyText.Number(value) ?? string.Empty,
                ["taxNumber"] = static value => PartyText.Number(value) ?? string.Empty,
                ["email"] = static value => PartyText.Email(value) ?? string.Empty,
            },
            // What a create refuses: the numbers of one country, compared as they are stored.
            Unique = [SameNumber(nameof(LoadCompany.RegistrationNumber), "Parties.Company.RegistrationNumberExists"), SameNumber(nameof(LoadCompany.TaxNumber), "Parties.Company.TaxNumberExists")],
            Create = static (s, request, record, ct) => Loading(s).CreateCompanyAsync(request, record.LegacyId, record.Mark, ct),
            Update = static (s, request, record, ct) => Loading(s).UpdateCompanyAsync(record.Id, request, record.Mark, ct),
        });
        services.AddEolentLoadWriter(new LoadWriter<LoadAddress>
        {
            Module = "parties",
            Entity = "CompanyAddress",
            RecordType = typeof(CompanyAddress),
            Create = static (s, request, record, ct) => Loading(s).CreateAddressAsync(request, ct),
        });
        services.AddEolentLoadWriter(new LoadWriter<LoadPerson>
        {
            Module = "parties",
            Entity = "Person",
            RecordType = typeof(Person),
            MayMark = PartiesLoading.PersonMarks,
            AsStored = new Dictionary<string, Func<string, string>> { ["email"] = static value => PartyText.Email(value) ?? string.Empty },
            // The index holds the address as it is stored; old rows that differ only in case or in spaces at the ends are one address.
            Unique = [new LoadUniqueRule([nameof(LoadPerson.Email)], "Parties.Person.EmailExists") { Compare = static value => PartyText.Email(value) ?? string.Empty }],
            Create = static (s, request, record, ct) => Loading(s).CreatePersonAsync(request, record.LegacyId, record.Mark, ct),
            Update = static (s, request, record, ct) => Loading(s).UpdatePersonAsync(record.Id, request, record.Mark, ct),
        });
        services.AddEolentLoadWriter(new LoadWriter<LoadRelationshipName>
        {
            Module = "parties",
            Entity = "RelationshipName",
            RecordType = typeof(RelationshipName),
            Unique = [new LoadUniqueRule([nameof(LoadRelationshipName.Code)], "Parties.RelationshipName.CodeExists") { Compare = static value => PartyText.Clean(value) ?? string.Empty }],
            Create = static (s, request, record, ct) => Loading(s).CreateRelationshipNameAsync(request, record.LegacyId, ct),
        });
        services.AddEolentLoadWriter(new LoadWriter<LoadMembership>
        {
            Module = "parties",
            Entity = "Membership",
            RecordType = typeof(Membership),
            MayMark = PartiesLoading.MembershipMarks,
            Create = static (s, request, record, ct) => Loading(s).CreateMembershipAsync(request, record.LegacyId, record.Mark, ct),
            Update = static (s, request, record, ct) => Loading(s).UpdateMembershipAsync(record.Id, request, record.Mark, ct),
        });
        return services;
    }

    private static LoadUniqueRule SameNumber(string field, string code)
        => new([nameof(LoadCompany.Country), field], code) { Compare = static value => PartyText.Number(value) ?? string.Empty };

    private static PartiesLoading Loading(IServiceProvider services) => services.GetRequiredService<PartiesLoading>();
}
