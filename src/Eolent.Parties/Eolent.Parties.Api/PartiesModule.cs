using System;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Eolent.Parties.Application;
using Eolent.Parties.Contracts;
using Eolent.Parties.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Eolent.Parties.Api;

/// <summary>
/// The Parties module: companies, people and who works where. Add it with <c>builder.AddModule(new PartiesModule())</c>; it registers its own model (<c>IModuleModel</c>), which the application's context takes from the container.
/// Map the operations with <c>endpoints.MapEolentParties()</c> and call <c>AddEolentListQueries()</c> for their cursors.
/// </summary>
public sealed class PartiesModule : EolentModule
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IModuleModel, PartiesModel>());
        services.TryAddScoped<ICompanyStore, EfCompanyStore>();
        services.TryAddScoped<IPersonLinkGuard, CallerPersonLinkGuard>();
        services.TryAddScoped<CompanyService>();
        services.TryAddScoped<IPersonStore, EfPersonStore>();
        services.TryAddScoped<IDistinctConfirmer, CallerDistinctConfirmer>();
        services.TryAddScoped<PersonService>();
        services.TryAddScoped<IRelationshipNameStore, EfRelationshipNameStore>();
        services.TryAddScoped<IMembershipStore, EfMembershipStore>();
        services.TryAddScoped<RelationshipNameService>();
        services.TryAddScoped<MembershipService>();
        services.TryAddScoped<IErasureStore, EfErasureStore>();
        services.TryAddScoped<ILegacyStore, EfLegacyStore>();
        services.TryAddSingleton<ILegacyKeyHasher, HmacLegacyKeyHasher>();
        services.TryAddScoped<IMigrationGuard, CallerMigrationGuard>();
        services.TryAddScoped<ErasureService>();
        services.TryAddScoped<MigrationService>();
        services.TryAddSingleton(TimeProvider.System);

        // Other modules use this one only through its Contracts project (ADR 0009).
        services.TryAddScoped<ICompanyLookup>(static provider => provider.GetRequiredService<CompanyService>());
        services.TryAddScoped<IPersonLookup>(static provider => provider.GetRequiredService<PersonService>());
        services.TryAddScoped<IMembershipLookup>(static provider => provider.GetRequiredService<MembershipService>());
        services.TryAddScoped<PartyWriter>();
        services.TryAddScoped<IPartyWriter>(static provider => provider.GetRequiredService<PartyWriter>());
        services.TryAddScoped<IPartiesMigration>(static provider => provider.GetRequiredService<MigrationService>());
    }
}
