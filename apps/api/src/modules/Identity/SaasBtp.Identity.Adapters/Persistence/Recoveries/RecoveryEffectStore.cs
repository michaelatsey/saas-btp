using MicroKit.Persistence.EntityFrameworkCore;
using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using SaasBtp.Identity.Adapters.Persistence.Sessions;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Recoveries;

/// <summary>
/// <see cref="IRecoveryEffectStore"/> on the scope's context and unit of work (ADR-ARCH-054 decisions 3 and 5,
/// ADR-ARCH-061 decision 5; #282).
/// </summary>
/// <remarks>
/// PostgreSQL ends a wait, with SQLSTATE 55P03 at <see cref="LockTimeout"/>, before the client gives up at
/// <see cref="CommandTimeout"/>: Npgsql's default command timeout is 30 s too, so the context's is raised, in the effect's
/// scope only. Either way the exception rolls the unit of work back.
/// </remarks>
internal sealed class RecoveryEffectStore(
    IdentityStoreDbContext context,
    ITransactionalUnitOfWork unitOfWork,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    IOpenIddictTokenStore<OpenIddictEntityFrameworkCoreToken<Guid>> tokens,
    IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>> authorizations) : IRecoveryEffectStore
{
    /// <summary>The longest wait for one lock (ADR-ARCH-054 decision 3).</summary>
    internal const string LockTimeout = "30s";

    /// <summary>The client's limit on one command, above <see cref="LockTimeout"/>.</summary>
    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);

    /// <inheritdoc />
    public async Task<TResult?> InUnitOfWorkAsync<TResult>(
        Func<CancellationToken, Task<TResult?>> operation, CancellationToken cancellationToken = default)
        where TResult : class
    {
        ArgumentNullException.ThrowIfNull(operation);

        context.Database.SetCommandTimeout(CommandTimeout);
        try
        {
            return await unitOfWork.ExecuteAsync(
                static async (run, token) =>
                {
                    await run.context.Database.ExecuteSqlInterpolatedAsync(
                        $"select set_config('lock_timeout', {LockTimeout}, true)", token).ConfigureAwait(false);
                    var result = await run.operation(token).ConfigureAwait(false) ?? throw new NothingToCommitException();
                    await run.unitOfWork.CommitAsync(token).ConfigureAwait(false);
                    return result;
                },
                (operation, context, unitOfWork),
                cancellationToken).ConfigureAwait(false);
        }
        catch (NothingToCommitException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public Task HoldAsync(AccountId other, CancellationToken cancellationToken = default) =>
        context.Database.ExecuteSqlInterpolatedAsync(
            $"select pg_advisory_xact_lock({AdvisoryLockKey.FromUuid(other.Value)})", cancellationToken);

    /// <inheritdoc />
    public async Task EndSessionsAsync(
        AccountId recovered, IReadOnlyCollection<Contact> removed, AccountId? ended, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(removed);

        var (subject, endedSubject) = (recovered.Value.ToString("D"), ended?.Value.ToString("D"));
        string[] subjects = endedSubject is null ? [subject] : [subject, endedSubject];
        var sessions = await sql.SqlQueryAsync<SessionRow>(
            $"""
            -- saasbtp: find the sessions a recovery's effect may end
            select a.id as "Id", a.subject as "Subject", a.properties as "Properties" from identity.authorizations a
            where a.subject = any({subjects})
            """,
            cancellationToken).ConfigureAwait(false);

        var lost = removed.Select(contact => contact.NormalizedValue).ToHashSet(StringComparer.Ordinal);
        string[] ids =
        [
            .. sessions
                .Where(session => session.Subject == endedSubject
                    || (SessionStore.ContactOf(session.Properties) is { } contact && lost.Contains(contact)))
                .Select(session => session.Id.ToString("D")),
        ];

        // The stores IdentityModule registers in place of OpenIddict's: these statements are their own.
        await ((IdentityTokenStore)tokens).RevokeByAuthorizationIdsAsync(ids, cancellationToken).ConfigureAwait(false);
        await ((IdentityAuthorizationStore)authorizations).RevokeByIdsAsync(ids, cancellationToken).ConfigureAwait(false);
    }

    private sealed class SessionRow
    {
        public Guid Id { get; set; }

        public string? Subject { get; set; }

        public string? Properties { get; set; }
    }

#pragma warning disable CA1032, CA1064 // Never leaves this class: it only rolls the unit of work back.
    private sealed class NothingToCommitException : Exception;
#pragma warning restore CA1032, CA1064
}
