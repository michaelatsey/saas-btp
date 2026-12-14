using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using OpenIddict.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.IntegrationTests.SignIn;
using SaasBtp.Identity.Adapters.Persistence;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static SaasBtp.Identity.Adapters.IntegrationTests.Scheduling.SchedulerHarness;

namespace SaasBtp.Identity.Adapters.IntegrationTests.OpenIddictStores;

/// <summary>
/// Each override changes the same rows as OpenIddict 7.9.0's statement, on rows in every state (ADR-ARCH-061
/// decision 3, #356 Done when 1): every token and authorization state is seeded in a unit of work that is
/// rolled back, once for OpenIddict's own store, constructed on the same context, and once for the host's.
/// The rows each run wrote are the same, with the same status after it, and so is the count each store
/// returned. A row counts as written when it was deleted or has a new row version (<c>ctid</c>): an
/// <c>update</c> writes a new version even when it sets the status the row already had, so a revocation
/// that also rewrites an already revoked row, or one that skips it, shows.
/// </summary>
/// <remarks>
/// <para>
/// In the prune collection: the prunes also lock and delete, then roll back, the old rows of the whole
/// database. The seeded rows are written in the unit of work's own transaction, so no other test sees them.
/// </para>
/// <para>
/// One difference is deliberate (ADR-ARCH-072, which partly supersedes decision 3's "OpenIddict's selection
/// is kept" for the token prune): the host's token prune keeps a redeemed refresh token that has an
/// expiration date until it expires. The test computes those rows from the seed and expects exactly OpenIddict's
/// rows less them. The tokens are seeded under both types OpenIddict stores and redeems, its refresh token
/// type and its authorization code type, so that an exclusion keyed on another type, or wider, shows. An
/// OpenIddict upgrade compares its selection with this one (ADR-ARCH-061, Consequences).
/// </para>
/// </remarks>
[Collection(OldEntries.Name)]
public sealed class SameRowsTests(IdentityDatabase database)
{
    public enum Method
    {
        TokensByAuthorization,
        TokensBySubject,
        TokensByAuthorizations,
        PruneTokens,
        AuthorizationsBySubject,
        AuthorizationsByIdentifiersOfOneSubject,
        PruneAuthorizations,
    }

    private static readonly string?[] TokenStatuses = ["valid", "inactive", "redeemed", "revoked", "rejected", null];
    private static readonly string?[] AuthorizationStatuses = ["valid", "revoked", null];
    private static readonly string?[] AuthorizationTypes = ["ad-hoc", "permanent", null];
    private static readonly string[] TokenTypes = [TokenTypeIdentifiers.RefreshToken, SignInRows.CodeType];

    [Theory]
    [InlineData(Method.TokensByAuthorization)]
    [InlineData(Method.TokensBySubject)]
    [InlineData(Method.TokensByAuthorizations)]
    [InlineData(Method.PruneTokens)]
    [InlineData(Method.AuthorizationsBySubject)]
    [InlineData(Method.AuthorizationsByIdentifiersOfOneSubject)]
    [InlineData(Method.PruneAuthorizations)]
    public async Task ADR_ARCH_061_EachOverrideChangesTheSameRowsAsOpenIddict(Method method)
    {
        var now = NowToTheMicrosecond();
        var seed = Seed.Build(now);
        await using var module = Module(database.Identity, new FakeTimeProvider(now));

        var openIddict = await WrittenAsync(module, seed, services => RunOpenIddictAsync(services, method, seed, now));
        var host = await WrittenAsync(module, seed, services => RunHostAsync(services, method, seed, now));

        Assert.NotEmpty(host.Rows);
        if (method is Method.PruneTokens)
        {
            // ADR-ARCH-072's exclusion: OpenIddict deletes these rows, the host keeps them.
            var kept = seed.KeptByTheTokenPrune(now - TimeSpan.FromDays(14), now);
            Assert.NotEmpty(kept);
            Assert.All(kept, id => Assert.Contains(new Change(id, "(deleted)"), openIddict.Rows));
            Assert.Equal(openIddict.Rows.Where(row => !kept.Contains(row.Id)), host.Rows);
            Assert.Equal(openIddict.Count - kept.Count, host.Count);
        }
        else
        {
            Assert.Equal(openIddict.Rows, host.Rows);
            Assert.Equal(openIddict.Count, host.Count);
        }

        if (method is not (Method.PruneTokens or Method.PruneAuthorizations))
        {
            // A revocation writes only seeded rows; a prune also deletes the old rows of earlier tests of
            // its collection that are still there, the same for both runs.
            Assert.Equal(host.Rows.Count, host.Count);
        }
    }

    /// <summary>
    /// The authorization revocation over a set, which OpenIddict lacks, changes exactly the authorizations
    /// listed, whatever their status, to revoked, and no other row (the plan's N4): listed here are some of
    /// every status, of the subject and of another; an already revoked one is written too, as OpenIddict's
    /// revocation by subject writes every authorization of the subject whatever its status.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_061_TheAuthorizationRevocationOverASetRevokesExactlyTheListedAuthorizations()
    {
        var now = NowToTheMicrosecond();
        var seed = Seed.Build(now);
        var listed = seed.Authorizations.Where((_, index) => index % 3 == 0).Select(row => row.Id).ToList();
        Assert.Contains(seed.Authorizations, row => listed.Contains(row.Id) && row.Subject == seed.Subject);
        Assert.Contains(seed.Authorizations, row => listed.Contains(row.Id) && row.Subject != seed.Subject);

        Assert.Contains(seed.Authorizations, row => listed.Contains(row.Id) && row.Status == "revoked");
        await using var module = Module(database.Identity, new FakeTimeProvider(now));

        var host = await WrittenAsync(module, seed, async services =>
            await Rows.Authorizations(services).RevokeByIdsAsync([.. listed.Select(id => id.ToString())], TestContext.Current.CancellationToken));

        var expected = listed
            .OrderBy(id => id.ToString(), StringComparer.Ordinal)
            .Select(id => new Change(id, "revoked"));
        Assert.Equal(expected, host.Rows);
        Assert.Equal(listed.Count, host.Count);
    }

    private static async Task<long> RunOpenIddictAsync(IServiceProvider services, Method method, Seed seed, DateTimeOffset now)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var cache = services.GetRequiredService<IMemoryCache>();
        var context = services.GetRequiredService<IOpenIddictEntityFrameworkCoreContext>();
        var options = services.GetRequiredService<IOptionsMonitor<OpenIddictEntityFrameworkCoreOptions>>();
        var tokens = new OpenIddictEntityFrameworkCoreTokenStore<
            OpenIddictEntityFrameworkCoreToken<Guid>, OpenIddictEntityFrameworkCoreApplication<Guid>, OpenIddictEntityFrameworkCoreAuthorization<Guid>, Guid>(cache, context, options);
        var authorizations = new OpenIddictEntityFrameworkCoreAuthorizationStore<
            OpenIddictEntityFrameworkCoreAuthorization<Guid>, OpenIddictEntityFrameworkCoreApplication<Guid>, OpenIddictEntityFrameworkCoreToken<Guid>, Guid>(cache, context, options);

        switch (method)
        {
            case Method.TokensByAuthorization:
                return await tokens.RevokeByAuthorizationIdAsync(seed.Session.ToString(), cancellationToken);
            case Method.TokensBySubject:
                return await tokens.RevokeBySubjectAsync(seed.Subject, cancellationToken);
            case Method.TokensByAuthorizations:
                // OpenIddict has no revocation over a set: the union of its revocation by authorization over each.
                var count = 0L;
                foreach (var session in seed.Sessions)
                    count += await tokens.RevokeByAuthorizationIdAsync(session.ToString(), cancellationToken);
                return count;
            case Method.PruneTokens:
                return await tokens.PruneAsync(now - TimeSpan.FromDays(14), cancellationToken);
            case Method.AuthorizationsBySubject:
            case Method.AuthorizationsByIdentifiersOfOneSubject:
                return await authorizations.RevokeBySubjectAsync(seed.Subject, cancellationToken);
            case Method.PruneAuthorizations:
                return await authorizations.PruneAsync(now - TimeSpan.FromDays(14), cancellationToken);
            default:
                throw new ArgumentOutOfRangeException(nameof(method), method, null);
        }
    }

    private static async Task<long> RunHostAsync(IServiceProvider services, Method method, Seed seed, DateTimeOffset now)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tokens = Rows.Tokens(services);
        var authorizations = Rows.Authorizations(services);

        switch (method)
        {
            case Method.TokensByAuthorization:
                return await tokens.RevokeByAuthorizationIdAsync(seed.Session.ToString(), cancellationToken);
            case Method.TokensBySubject:
                return await tokens.RevokeBySubjectAsync(seed.Subject, cancellationToken);
            case Method.TokensByAuthorizations:
                return await tokens.RevokeByAuthorizationIdsAsync([.. seed.Sessions.Select(id => id.ToString())], cancellationToken);
            case Method.PruneTokens:
                return await tokens.PruneAsync(now - TimeSpan.FromDays(14), cancellationToken);
            case Method.AuthorizationsBySubject:
                return await authorizations.RevokeBySubjectAsync(seed.Subject, cancellationToken);
            case Method.AuthorizationsByIdentifiersOfOneSubject:
                return await authorizations.RevokeByIdsAsync(
                    [.. seed.Authorizations.Where(row => row.Subject == seed.Subject).Select(row => row.Id.ToString())], cancellationToken);
            case Method.PruneAuthorizations:
                return await authorizations.PruneAsync(now - TimeSpan.FromDays(14), cancellationToken);
            default:
                throw new ArgumentOutOfRangeException(nameof(method), method, null);
        }
    }

    /// <summary>
    /// Seeds <paramref name="seed"/> and reads its rows' versions, runs <paramref name="operation"/>, reads
    /// them again, all in one unit of work, then rolls it back: the seeded rows the run wrote, and the count
    /// the store returned.
    /// </summary>
    private static async Task<Written> WrittenAsync(ModuleServices module, Seed seed, Func<IServiceProvider, Task<long>> operation)
    {
        try
        {
            await module.InUnitOfWorkAsync(async services =>
            {
                var sql = services.GetRequiredService<IUnitOfWorkSqlQuery<IdentityStoreDbContext>>();
                await seed.InsertAsync(services.GetRequiredService<IdentityStoreDbContext>());
                var before = await seed.ReadAsync(sql);
                var count = await operation(services);
                var after = await seed.ReadAsync(sql);
                throw new RolledBack(new Written(Seed.Compare(before, after), count));
            });
        }
        catch (RolledBack rolledBack)
        {
            return rolledBack.Written;
        }

        throw new InvalidOperationException("The unit of work committed.");
    }

    /// <summary>One seeded row the run wrote: its identifier, and its status after the run, or <c>(deleted)</c>.</summary>
    internal sealed record Change(Guid Id, string? Status);

    /// <summary>What a run wrote: the seeded rows, in identifier order, and the count its store returned.</summary>
    internal sealed record Written(IReadOnlyList<Change> Rows, long Count);

    /// <summary>
    /// A seeded row, as read in the unit of work: its status and its row version (<c>ctid</c>), or
    /// <c>Gone</c> when the run deleted it.
    /// </summary>
    internal sealed class RowState
    {
        public Guid Id { get; init; }

        public string? Status { get; init; }

        public string? Version { get; init; }

        public bool Gone { get; init; }
    }

    private sealed class RolledBack(Written written) : Exception("Rolled back on purpose.")
    {
        public Written Written => written;
    }

    internal sealed record AuthorizationRow(Guid Id, string? Status, string? Type, DateTime? Created, string Subject);

    internal sealed record TokenRow(Guid Id, string Type, string? Status, DateTime? Created, DateTime? Expires, string Subject, Guid? Authorization);

    /// <summary>
    /// Rows in every state: token status (valid, inactive, redeemed, revoked, rejected, null), with no
    /// authorization or one valid, revoked or of null status, created old, young or at null, expiring in the
    /// past, the future or at null, of the subject or another; authorization status (valid, revoked, null),
    /// type (ad-hoc, permanent, null), created old, young or at null, of the subject or another, with tokens
    /// or none.
    /// </summary>
    internal sealed class Seed
    {
        public required string Subject { get; init; }

        public required IReadOnlyList<AuthorizationRow> Authorizations { get; init; }

        public required IReadOnlyList<TokenRow> Tokens { get; init; }

        /// <summary>An authorization of the subject that has tokens of every state.</summary>
        public Guid Session => Sessions[0];

        /// <summary>Authorizations that have tokens, one of each status, of the subject and of another.</summary>
        public required IReadOnlyList<Guid> Sessions { get; init; }

        public static Seed Build(DateTimeOffset now)
        {
            var subject = Guid.NewGuid().ToString();
            var other = Guid.NewGuid().ToString();
            DateTime?[] created = [(now - Rows.Old).UtcDateTime, (now - TimeSpan.FromDays(1)).UtcDateTime, null];
            DateTime?[] expires = [(now - TimeSpan.FromDays(1)).UtcDateTime, (now + TimeSpan.FromDays(10)).UtcDateTime, null];
            string[] subjects = [subject, other];

            var authorizations = new List<(AuthorizationRow Row, bool WithTokens)>();
            foreach (var status in AuthorizationStatuses)
                foreach (var type in AuthorizationTypes)
                    foreach (var date in created)
                        foreach (var who in subjects)
                            foreach (var withTokens in new[] { true, false })
                                authorizations.Add((new AuthorizationRow(Guid.CreateVersion7(), status, type, date, who), withTokens));

            var sessionsByStatus = AuthorizationStatuses.ToDictionary(
                status => status ?? "(null)",
                status => authorizations.Where(entry => entry.WithTokens && entry.Row.Status == status).Select(entry => entry.Row).ToList());

            var tokens = new List<TokenRow>();
            var index = 0;
            foreach (var type in TokenTypes)
                foreach (var status in TokenStatuses)
                    foreach (var authorizationStatus in new[] { "(none)", "valid", "revoked", "(null)" })
                        foreach (var date in created)
                            foreach (var expiry in expires)
                                foreach (var who in subjects)
                                {
                                    Guid? authorization = authorizationStatus == "(none)"
                                        ? null
                                        : sessionsByStatus[authorizationStatus][index++ % sessionsByStatus[authorizationStatus].Count].Id;
                                    tokens.Add(new TokenRow(Guid.CreateVersion7(), type, status, date, expiry, who, authorization));
                                }

            var sessions = new List<Guid>
            {
                sessionsByStatus["valid"].First(row => row.Subject == subject).Id,
                sessionsByStatus["revoked"].First(row => row.Subject == other).Id,
                sessionsByStatus["(null)"].First(row => row.Subject == subject).Id,
            };

            return new Seed
            {
                Subject = subject,
                Authorizations = [.. authorizations.Select(entry => entry.Row)],
                Tokens = tokens,
                Sessions = sessions,
            };
        }

        public async Task InsertAsync(IdentityStoreDbContext context)
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var authorizationIds = Authorizations.Select(row => row.Id).ToArray();
            var authorizationStatuses = Authorizations.Select(row => row.Status).ToArray();
            var authorizationTypes = Authorizations.Select(row => row.Type).ToArray();
            var authorizationCreated = Authorizations.Select(row => row.Created).ToArray();
            var authorizationSubjects = Authorizations.Select(row => row.Subject).ToArray();
            await context.Database.ExecuteSqlAsync(
                $"""
                insert into identity.authorizations (id, status, type, creation_date, subject)
                select * from unnest({authorizationIds}, {authorizationStatuses}::text[], {authorizationTypes}::text[],
                  {authorizationCreated}::timestamptz[], {authorizationSubjects}::text[])
                """,
                cancellationToken);

            var tokenIds = Tokens.Select(row => row.Id).ToArray();
            var tokenStatuses = Tokens.Select(row => row.Status).ToArray();
            var tokenCreated = Tokens.Select(row => row.Created).ToArray();
            var tokenExpires = Tokens.Select(row => row.Expires).ToArray();
            var tokenSubjects = Tokens.Select(row => row.Subject).ToArray();
            var tokenAuthorizations = Tokens.Select(row => row.Authorization).ToArray();
            var tokenTypes = Tokens.Select(row => row.Type).ToArray();
            await context.Database.ExecuteSqlAsync(
                $"""
                insert into identity.tokens (id, status, creation_date, expiration_date, subject, authorization_id, type)
                select * from unnest({tokenIds}, {tokenStatuses}::text[], {tokenCreated}::timestamptz[],
                  {tokenExpires}::timestamptz[], {tokenSubjects}::text[], {tokenAuthorizations}::uuid[], {tokenTypes}::text[])
                """,
                cancellationToken);
        }

        /// <summary>
        /// The seeded tokens ADR-ARCH-072 keeps from the token prune that OpenIddict's selection would delete:
        /// a redeemed refresh token created before <paramref name="threshold"/>, with an expiration date not
        /// before <paramref name="now"/>, of no authorization or a valid one.
        /// </summary>
        public HashSet<Guid> KeptByTheTokenPrune(DateTimeOffset threshold, DateTimeOffset now)
        {
            var valid = Authorizations.Where(row => row.Status == "valid").Select(row => row.Id).ToHashSet();
            return
            [
                .. Tokens
                    .Where(row => row.Type == TokenTypeIdentifiers.RefreshToken && row.Status == "redeemed"
                        && row.Created < threshold.UtcDateTime && row.Expires >= now.UtcDateTime
                        && (row.Authorization is null || valid.Contains(row.Authorization.Value)))
                    .Select(row => row.Id),
            ];
        }

        /// <summary>Every seeded row as it stands in the unit of work.</summary>
        public async Task<IReadOnlyDictionary<Guid, RowState>> ReadAsync(IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql)
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var authorizationIds = Authorizations.Select(row => row.Id).ToArray();
            var tokenIds = Tokens.Select(row => row.Id).ToArray();
            var rows = await sql.SqlQueryAsync<RowState>(
                $"""
                select s.id as "Id", coalesce(a.status, t.status) as "Status",
                  coalesce(a.ctid::text, t.ctid::text) as "Version", (a.id is null and t.id is null) as "Gone"
                from unnest({authorizationIds} || {tokenIds}) as s(id)
                left join identity.authorizations a on a.id = s.id
                left join identity.tokens t on t.id = s.id
                """,
                cancellationToken);
            return rows.ToDictionary(row => row.Id);
        }

        /// <summary>
        /// The seeded rows written between <paramref name="before"/> and <paramref name="after"/>: deleted, or
        /// with a new row version, in identifier order.
        /// </summary>
        public static IReadOnlyList<Change> Compare(IReadOnlyDictionary<Guid, RowState> before, IReadOnlyDictionary<Guid, RowState> after)
        {
            Assert.All(before.Values, row => Assert.False(row.Gone));
            return
            [
                .. after.Values
                    .Where(row => row.Gone || row.Version != before[row.Id].Version)
                    .Select(row => new Change(row.Id, row.Gone ? "(deleted)" : row.Status))
                    .OrderBy(change => change.Id.ToString(), StringComparer.Ordinal),
            ];
        }
    }
}
