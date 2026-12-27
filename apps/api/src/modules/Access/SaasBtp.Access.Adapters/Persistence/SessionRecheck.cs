using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Adapters.Persistence;

/// <summary>
/// The re-check of the session by the module's units of work (ADR-ARCH-054 decision 4): the copied provider
/// runs it, with the statement the host gives, since the module names no object of another schema.
/// </summary>
internal static class SessionRecheck
{
    /// <summary>
    /// The re-check of a host that gave none: it returns no row, which the provider refuses with an exception
    /// naming <see cref="SessionRecheckOptions.CheckSql"/>, before any statement of the module.
    /// </summary>
    private static readonly SessionRecheckOptions NoneGiven = new() { CheckSql = "select true where @session is null" };

    /// <summary>The re-check the host registered in <paramref name="services"/>, or one that lets no unit of work run.</summary>
    public static SessionRecheckOptions Of(IServiceCollection services) =>
        services.LastOrDefault(service => service.ServiceType == typeof(SessionRecheckOptions))?.ImplementationInstance as SessionRecheckOptions
        ?? NoneGiven;

    /// <summary>Awaits <paramref name="unitOfWork"/>, its session found ended told as the Features port tells it.</summary>
    /// <exception cref="SessionEndedException">The session of the unit of work has ended: nothing of it ran.</exception>
    public static async Task<TResult> OrSessionEnded<TResult>(this Task<TResult> unitOfWork)
    {
        try
        {
            return await unitOfWork.ConfigureAwait(false);
        }
        catch (UnitOfWorkSessionEndedException)
        {
            throw new SessionEndedException();
        }
    }
}
