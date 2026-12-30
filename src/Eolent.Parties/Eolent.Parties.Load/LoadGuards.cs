using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Loading;
using Eolent.Parties.Application;

namespace Eolent.Parties.Load;

// The module asks its caller's permissions for two things. A load program has no caller and sets up no permissions, and other modules read companies and people through the services that hold these two.
internal sealed class LoadPersonLinkGuard : IPersonLinkGuard
{
    public Task RequireAsync(CancellationToken cancellationToken) => LoadScope.IsActive ? Task.CompletedTask : throw EolentException.Forbidden();
}

internal sealed class LoadDistinctConfirmer : IDistinctConfirmer
{
    public Task<Guid?> ConfirmerAsync(CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);
}
