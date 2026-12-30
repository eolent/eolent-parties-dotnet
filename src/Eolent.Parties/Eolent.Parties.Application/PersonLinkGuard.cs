using System.Threading;
using System.Threading.Tasks;

namespace Eolent.Parties.Application;

/// <summary>Who may link a company to a person (PRD C7): the caller needs <c>Parties.People.Read</c> besides the permission of the company operation.</summary>
public interface IPersonLinkGuard
{
    /// <summary>Throws <c>403 Eolent.Forbidden</c> unless the caller may read people.</summary>
    Task RequireAsync(CancellationToken cancellationToken);
}
