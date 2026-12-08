using System.Data.Common;

namespace SaasBtp.Identity.Features;

/// <summary>
/// How the module's endpoints name a failure in their log: by class, never by a value of the request
/// or an exception message (contract.md §6). The Access module's own, copied, since a module references
/// no other module's Features (ADR-ARCH-034 decision 1). It depends on no ASP.NET Core type.
/// </summary>
internal static class EndpointFailure
{
    /// <summary>The class of a failure: the type names of the exception and its inner ones, and a database's SQLSTATE.</summary>
    public static string ClassOf(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        var parts = new List<string>();
        for (var current = failure; current is not null; current = current.InnerException)
        {
            parts.Add(current is DbException { SqlState: { } state } ? $"{current.GetType().Name} (SQLSTATE {state})" : current.GetType().Name);
        }

        return string.Join(" <- ", parts);
    }
}
