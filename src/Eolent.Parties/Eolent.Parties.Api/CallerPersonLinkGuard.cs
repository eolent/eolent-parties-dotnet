using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Errors;
using Eolent.Parties.Application;

namespace Eolent.Parties.Api;

/// <summary>Lets the caller link a company to a person when they hold <c>Parties.People.Read</c> (PRD C7).</summary>
public sealed class CallerPersonLinkGuard : IPersonLinkGuard
{
    /// <summary>The permission that linking needs.</summary>
    public const string Permission = "Parties.People.Read";

    private readonly ICallerAccessor _caller;
    private readonly IPermissionChecker _permissions;

    /// <summary>Creates the guard; it lives as long as the request.</summary>
    public CallerPersonLinkGuard(ICallerAccessor caller, IPermissionChecker permissions)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(permissions);
        _caller = caller;
        _permissions = permissions;
    }

    /// <inheritdoc />
    public async Task RequireAsync(CancellationToken cancellationToken)
    {
        var caller = _caller.Current ?? throw EolentException.Unauthenticated();
        if (!await _permissions.HasAsync(caller, Permission, cancellationToken).ConfigureAwait(false))
        {
            throw EolentException.Forbidden();
        }
    }
}
