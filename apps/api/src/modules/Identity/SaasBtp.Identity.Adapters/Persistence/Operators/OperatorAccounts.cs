using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using MicroKit.Domain.ValueObjects.Common;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.Persistence;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.Ports;

using SaasBtp.Identity.Adapters.OperatorConsole;

namespace SaasBtp.Identity.Adapters.Persistence.Operators;

/// <summary>
/// The operator accounts (ADR-ARCH-050 decision 2, ADR-ARCH-074 decisions 1 and 5): their creation by the
/// maintainer, outside any person flow, with a single-use enrolment secret, and the reads the console's units of
/// work share.
/// </summary>
/// <remarks>
/// <para>
/// An operator account is an Identity user whose <c>UserName</c> is its identifier, as a person's is, holding
/// the claims <c>role</c> = <c>operator</c> and <c>display_name</c>, and no contact: the person flows reach an
/// account through a contact only, so they never reach it. Its enrolment secret is 256 random bits, stored only
/// as its SHA-256 with its expiry, one hour after the creation, as the Identity token <c>console</c> /
/// <c>enrolment</c> of the account (<c>identity.account_tokens</c>).
/// </para>
/// <para>
/// Every unit of work here takes the account row <c>for update</c> before any of its claims, tokens or
/// passkeys (ADR-ARCH-057 decision 5 (e)); the creation inserts the row first.
/// </para>
/// </remarks>
internal static class OperatorAccounts
{
    /// <summary>The Identity token's login provider of an enrolment secret.</summary>
    public const string TokenProvider = "console";

    /// <summary>The Identity token's name of an enrolment secret.</summary>
    public const string TokenName = "enrolment";

    /// <summary>The actor of the maintainer's creation (<c>sql.md</c> "Audit / lifecycle").</summary>
    public const string Maintainer = "maintainer";

    /// <summary>How long an enrolment secret is valid.</summary>
    public static readonly TimeSpan EnrolmentLifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Creates an operator account and its enrolment secret, in one unit of work of a scope of its own, and returns
    /// its enrolment link: the identity host's origin, <c>/console/enrol</c>, the secret in the fragment.
    /// </summary>
    public static async Task<string> CreateAsync(IServiceProvider root, string displayName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        var name = (displayName ?? string.Empty).Trim();
        if (name.Length is 0 or > 100 || name.Any(char.IsControl))
            throw new ArgumentException("An operator's display name is 1 to 100 characters, none a control character.", nameof(displayName));

        var scope = root.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var origin = services.GetRequiredService<IMessageSettingsSource>().Settings?.IdentityOrigin
                ?? throw new InvalidOperationException("create-operator needs the whole Messages group set and valid (Messages:PlatformName, Messages:OperatorPhone, Messages:OperatorEmail, Messages:IdentityOrigin): Messages:IdentityOrigin is the passkeys' origin.");
            var clock = services.GetRequiredService<TimeProvider>();
            var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

            await services.GetRequiredService<ITransactionalUnitOfWork>().ExecuteAsync(
                static async (run, _) =>
                {
                    var users = run.services.GetRequiredService<UserManager<AccountUser>>();
                    var now = run.clock.GetUtcNow();
                    var account = new AccountUser
                    {
                        CreatedAt = now,
                        CreatedBy = new Actor(Maintainer).Value,
                    };
                    account.UserName = account.Id.ToString("D");
                    Succeeded(await users.CreateAsync(account).ConfigureAwait(false));
                    Succeeded(await users.AddClaimsAsync(account,
                        [new Claim(ConsoleNames.RoleClaim, ConsoleNames.OperatorRole), new Claim(ConsoleNames.DisplayNameClaim, run.name)]).ConfigureAwait(false));
                    Succeeded(await users.SetAuthenticationTokenAsync(
                        account, TokenProvider, TokenName, TokenValue(run.secret, now + EnrolmentLifetime)).ConfigureAwait(false));
                },
                (services, clock, name, secret),
                cancellationToken).ConfigureAwait(false);

            return $"{origin}{ConsoleNames.Enrol}#{secret}";
        }
    }

    /// <summary>
    /// Whether the account holds the operator role, read without a lock, so that a request naming any account
    /// takes no lock on a row that is not an operator's.
    /// </summary>
    public static Task<bool> IsOperatorAsync(IdentityStoreDbContext context, Guid account, CancellationToken cancellationToken) =>
        context.UserClaims.AsNoTracking().AnyAsync(
            claim => claim.UserId == account && claim.ClaimType == ConsoleNames.RoleClaim && claim.ClaimValue == ConsoleNames.OperatorRole,
            cancellationToken);

    /// <summary>Takes the account row <c>for update</c>: true when it exists.</summary>
    public static async Task<bool> HoldAsync(IdentityStoreDbContext context, Guid account, CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("An account is held only in a unit of work's transaction.");

        var held = await context.Database
            .SqlQuery<Guid>($"select id as \"Value\" from identity.accounts where id = {account} for update")
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return held.Count == 1;
    }

    /// <summary>
    /// The account whose valid enrolment secret this is, read from the database itself, never from the context's
    /// tracked entities, so that a read under the account's lock sees what committed before it.
    /// </summary>
    public static async Task<Guid?> EnrolmentAccountAsync(
        IdentityStoreDbContext context, string secret, TimeProvider clock, CancellationToken cancellationToken)
    {
        var prefix = Digest(secret) + ".";
        var rows = await context.Database
            .SqlQuery<EnrolmentRow>(
                $"select user_id as \"Account\", value as \"Value\" from identity.account_tokens where login_provider = {TokenProvider} and name = {TokenName} and left(value, {prefix.Length}) = {prefix}")
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows is not [var row] || row.Value is null)
            return null;

        return long.TryParse(row.Value.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            && clock.GetUtcNow() < DateTimeOffset.FromUnixTimeSeconds(expires)
                ? row.Account
                : null;
    }

    /// <summary>Sets the account's modification audit: now, by <paramref name="actor"/>.</summary>
    public static void Touch(AccountUser account, TimeProvider clock, Guid actor)
    {
        account.UpdatedAt = clock.GetUtcNow();
        account.UpdatedBy = new Actor(actor.ToString("D")).Value;
    }

    /// <summary>The stored value of a secret: its SHA-256 in lowercase hexadecimal, a dot, its expiry in Unix seconds.</summary>
    internal static string TokenValue(string secret, DateTimeOffset expires) =>
        string.Create(CultureInfo.InvariantCulture, $"{Digest(secret)}.{expires.ToUnixTimeSeconds()}");

    private static string Digest(string secret) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static void Succeeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException("Creating the operator account failed: " + string.Join(", ", result.Errors.Select(error => error.Code)));
    }

    private sealed record EnrolmentRow(Guid Account, string? Value);
}
