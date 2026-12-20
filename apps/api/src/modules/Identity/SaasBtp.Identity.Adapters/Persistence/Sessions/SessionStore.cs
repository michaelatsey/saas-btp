using System.Text.Json;
using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using OpenIddict.Server;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Adapters.Persistence.OpenIddictStores;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SaasBtp.Identity.Adapters.Persistence.Sessions;

/// <summary>
/// The sessions of a signed-in person on OpenIddict's authorizations and tokens, in the request's own unit of
/// work (ADR-ARCH-057 decisions 4 and 5, ADR-ARCH-061 decisions 2 and 5; #274).
/// </summary>
/// <remarks>
/// <para>
/// An ending revokes the tokens, (f), in one statement over every ended session, then locks and revokes the
/// authorizations, (g), in one statement too, the caller's own among them: that statement is the caller's
/// re-read. The tokens go through <see cref="IdentityTokenStore.RevokeByAuthorizationIdsAsync"/>, which does
/// not record them in <see cref="SessionsToEnd"/>: a person ends these sessions, no token was presented again.
/// </para>
/// <para>
/// A session is active for 30 days from its sign-in, its authorization's creation (ADR-ARCH-044 decision 4):
/// the server's refresh token lifetime, as <see cref="SignIn.SessionDeadline"/> reads it. Each re-read
/// compares it with the clock once the session's row is held, not before: the wait for that row may last past
/// the 30 days.
/// </para>
/// </remarks>
internal sealed class SessionStore(
    ITransactionalUnitOfWork unitOfWork,
    IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql,
    IOpenIddictTokenStore<OpenIddictEntityFrameworkCoreToken<Guid>> tokens,
    IOpenIddictAuthorizationStore<OpenIddictEntityFrameworkCoreAuthorization<Guid>> authorizations,
    IOptionsMonitor<OpenIddictServerOptions> server,
    TimeProvider clock) : ISessionStore
{
    /// <inheritdoc />
    public async Task<TOutcome?> InUnitOfWorkAsync<TOutcome>(
        Func<CancellationToken, Task<TOutcome?>> operation, Func<TOutcome, bool> rolledBack, CancellationToken cancellationToken = default)
        where TOutcome : class
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(rolledBack);

        TOutcome? refused = null;
        try
        {
            // An exception is what rolls the unit of work back. An outcome flushes what the operation changed
            // through the unit of work (a code challenge, an added contact, the account's stamp), after the
            // session's re-read, the operation's last lock: ExecuteAsync commits without that flush.
            return await unitOfWork.ExecuteAsync(
                static async (run, token) =>
                {
                    var outcome = await run.operation(token).ConfigureAwait(false) ?? throw new SessionEndedException();
                    if (run.rolledBack(outcome))
                    {
                        run.refuse(outcome);
                        throw new OutcomeRolledBackException();
                    }

                    await run.unitOfWork.CommitAsync(token).ConfigureAwait(false);
                    return outcome;
                },
                (operation, rolledBack, refuse: (Action<TOutcome>)(outcome => refused = outcome), unitOfWork),
                cancellationToken).ConfigureAwait(false);
        }
        catch (SessionEndedException)
        {
            return null;
        }
        catch (OutcomeRolledBackException)
        {
            return refused;
        }
        catch (PersistenceException failure) when (TakenContact.IsCauseOf(failure))
        {
            throw new ContactTakenException(failure);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The authorization's <c>contact</c> property, which the sign-in writes when it creates it
    /// (<see cref="SignIn.AuthorizationSignIn.ContactProperty"/>), read with no lock: no statement changes it.
    /// </remarks>
    public async Task<string?> SignedInContactAsync(SignedInPerson person, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);

        var properties = await sql.SqlQueryAsync<string?>(
            $"""
            -- saasbtp: read the contact a session was signed in with
            select a.properties as "Value" from identity.authorizations a
            where a.id = {person.Session} and a.subject = {SubjectOf(person)}
            """,
            cancellationToken).ConfigureAwait(false);
        return properties.Count == 1 ? ContactOf(properties[0]) : null;
    }

    /// <summary>The contact a session was signed in with, from its authorization's <paramref name="properties"/>, or null when they name none.</summary>
    internal static string? ContactOf(string? properties)
    {
        if (properties is not { } json)
            return null;

        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty(SignIn.AuthorizationSignIn.ContactProperty, out var contact)
            && contact.ValueKind == JsonValueKind.String
                ? contact.GetString()
                : null;
    }

    /// <inheritdoc />
    public async Task<bool> HoldAsync(SignedInPerson person, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);

        var held = await sql.SqlQueryAsync<DateTime?>(
            $"""
            -- saasbtp: hold the session of a signed-in person
            select a.creation_date as "Value" from identity.authorizations a
            where a.id = {person.Session} and a.subject = {SubjectOf(person)} and a.status = {Statuses.Valid}
            for share of a
            """,
            cancellationToken).ConfigureAwait(false);

        return held.Count == 1 && IsWithinItsThirtyDays(held[0]);
    }

    /// <inheritdoc />
    public Task<bool> EndAsync(SignedInPerson person, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);

        return EndAsync(person, [person.Session], cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> EndOthersAsync(SignedInPerson person, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);

        // The account's row is held for update: a sign-in, which creates a session, waits for it.
        var others = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: find the other sessions of an account
            select a.id as "Value" from identity.authorizations a
            where a.subject = {SubjectOf(person)} and a.status = {Statuses.Valid} and a.id <> {person.Session}
            order by a.id
            """,
            cancellationToken).ConfigureAwait(false);

        return await EndAsync(person, others, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task EndAllAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        var subject = account.Value.ToString("D");
        var sessions = await sql.SqlQueryAsync<Guid>(
            $"""
            -- saasbtp: find every session of an account
            select a.id as "Value" from identity.authorizations a
            where a.subject = {subject} and a.status = {Statuses.Valid}
            order by a.id
            """,
            cancellationToken).ConfigureAwait(false);

        string[] ended = [.. sessions.Select(session => session.ToString("D"))];
        await ((IdentityTokenStore)tokens).RevokeByAuthorizationIdsAsync(ended, cancellationToken).ConfigureAwait(false);
        await ((IdentityAuthorizationStore)authorizations).RevokeByIdsAsync(ended, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> EndAsync(SignedInPerson person, IReadOnlyCollection<Guid> ended, CancellationToken cancellationToken)
    {
        // The stores IdentityModule registers in place of OpenIddict's: these statements are their own.
        await ((IdentityTokenStore)tokens)
            .RevokeByAuthorizationIdsAsync([.. ended.Select(session => session.ToString("D"))], cancellationToken).ConfigureAwait(false);

        return await ((IdentityAuthorizationStore)authorizations)
            .RevokeFromSessionAsync(person.Session, SubjectOf(person), IsWithinItsThirtyDays, ended, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether a session signed in at that instant is less than 30 days old now.</summary>
    private bool IsWithinItsThirtyDays(DateTime? signedInAt) =>
        signedInAt > (clock.GetUtcNow() - server.CurrentValue.RefreshTokenLifetime!.Value).UtcDateTime;

    /// <summary>The account as OpenIddict's entries name it.</summary>
    private static string SubjectOf(SignedInPerson person) => person.Account.Value.ToString("D");

#pragma warning disable CA1032, CA1064 // Never leaves this class: it only rolls the unit of work back.
    private sealed class SessionEndedException : Exception;

    private sealed class OutcomeRolledBackException : Exception;
#pragma warning restore CA1032, CA1064
}
