using Npgsql;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>
/// The three rows of a creation are committed together or not at all, on every column they share, workspace and
/// creator included (contract.md BP-006 §3).
/// </summary>
public sealed class ThreeRowsTests(SiteDatabase database)
{
    private const string ReceiptToSite = "fk_creation_receipts__sites";
    private const string ScopeToSite = "fk_creation_scopes__sites";
    private const string SiteToReceipt = "fk_sites__creation_receipts";
    private const string SiteToScope = "fk_sites__creation_scopes";

    private static readonly string[] AllRows = ["receipt", "scope", "site"];

    /// <summary>Each row alone, and each pair, as the API and as a role that no policy limits.</summary>
    [Theory]
    [InlineData("receipt", new[] { ReceiptToSite })]
    [InlineData("scope", new[] { ScopeToSite })]
    [InlineData("site", new[] { SiteToReceipt, SiteToScope })]
    [InlineData("receipt scope", new[] { ReceiptToSite, ScopeToSite })]
    [InlineData("receipt site", new[] { SiteToScope })]
    [InlineData("scope site", new[] { SiteToReceipt })]
    public async Task Design167_V1_AMissingRowIsRefusedAtCommit(string rows, string[] keys)
    {
        var company = await Company.FoundAsync(database);
        foreach (var connection in new[] { database.Api, database.Superuser })
        {
            var reference = Guid.CreateVersion7();
            await using (var session = await Session.BeginAsync(connection, company.Owner.UserId))
            {
                foreach (var row in rows.Split(' '))
                {
                    await InsertAsync(session, row, reference, company.WorkspaceId, company.Owner.Actor);
                }

                await RefusedAtCommitAsync(session, keys);
            }

            Assert.Equal(Rows.None, await database.StoredAsync(reference));
        }
    }

    /// <summary>As the API: the author may create in both workspaces, so only the keys refuse the difference.</summary>
    [Fact]
    public async Task Design167_V1_AScopeOfAnotherWorkspaceIsRefusedAtCommit()
    {
        var company = await Company.FoundAsync(database);
        var other = await Company.FoundAsync(database, company.Owner);
        var reference = Guid.CreateVersion7();

        await using (var session = await database.AsAsync(company.Owner.UserId))
        {
            await session.InsertReceiptAsync(reference, company.Owner.Actor);
            await session.InsertScopeAsync(reference, other.WorkspaceId, company.Owner.Actor);
            await session.InsertSiteAsync(reference, company.WorkspaceId, company.Owner.Actor);
            await RefusedAtCommitAsync(session, ScopeToSite, SiteToScope);
        }

        Assert.Equal(Rows.None, await database.StoredAsync(reference));
    }

    /// <summary>
    /// The record that differs is written by the superuser, since a policy would refuse it before the keys are read. The
    /// rest of the creation is the API's: it writes the two other rows as their author, and commits.
    /// </summary>
    [Theory]
    [InlineData("receipt", new[] { ReceiptToSite, SiteToReceipt })]
    [InlineData("scope", new[] { ScopeToSite, SiteToScope })]
    public async Task Design167_V1_ARecordOfAnotherCreatorIsRefusedAtCommit(string different, string[] keys)
    {
        var company = await Company.FoundAsync(database);
        var other = await company.AddParticipantAsync();
        var reference = Guid.CreateVersion7();

        await using (var session = await Session.BeginAsync(database.Superuser, company.Owner.UserId))
        {
            await InsertAsync(session, different, reference, company.WorkspaceId, other.Actor);
            await session.ExecuteAsync("set local role saasbtp_api");
            foreach (var row in AllRows.Where(row => row != different))
            {
                await InsertAsync(session, row, reference, company.WorkspaceId, company.Owner.Actor);
            }

            Assert.Equal("saasbtp_api", await session.ScalarAsync<string>("select current_user::text"));

            await RefusedAtCommitAsync(session, keys);
        }

        Assert.Equal(Rows.None, await database.StoredAsync(reference));
    }

    [Theory]
    [InlineData("receipt scope site")]
    [InlineData("site scope receipt")]
    public async Task Design167_V1_TheThreeRowsTogetherAreCommittedInAnyOrder(string order)
    {
        var company = await Company.FoundAsync(database);
        var reference = Guid.CreateVersion7();

        await using (var session = await database.AsAsync(company.Owner.UserId))
        {
            foreach (var row in order.Split(' '))
            {
                await InsertAsync(session, row, reference, company.WorkspaceId, company.Owner.Actor);
            }

            await session.CommitAsync();
        }

        Assert.Equal(Rows.All, await database.StoredAsync(reference));
    }

    /// <summary>A key with a null column is not checked, and a key that is not deferred would refuse the first row.</summary>
    [Fact]
    public async Task Design167_V1_TheKeysAreDeferredAndNoneOfTheirColumnsMayBeNull()
    {
        Assert.Equal(
            [$"{ReceiptToSite}:true:true", $"{ScopeToSite}:true:true", $"{SiteToReceipt}:true:true", $"{SiteToScope}:true:true"],
            await database.ReadAsync("""
                select k.conname || ':' || (k.condeferrable and k.condeferred) || ':' || bool_and(a.attnotnull)
                from pg_constraint k
                join pg_attribute a on (a.attrelid = k.conrelid and a.attnum = any(k.conkey))
                    or (a.attrelid = k.confrelid and a.attnum = any(k.confkey))
                where k.connamespace = 'site'::regnamespace and k.contype = 'f'
                group by k.conname, k.condeferrable, k.condeferred
                order by k.conname
                """));
    }

    private static Task InsertAsync(Session session, string row, Guid reference, Guid workspace, string createdBy) => row switch
    {
        "receipt" => session.InsertReceiptAsync(reference, createdBy),
        "scope" => session.InsertScopeAsync(reference, workspace, createdBy),
        "site" => session.InsertSiteAsync(reference, workspace, createdBy),
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row."),
    };

    private static async Task RefusedAtCommitAsync(Session session, params string[] keys)
    {
        var refusal = await Assert.ThrowsAsync<PostgresException>(session.CommitAsync);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, refusal.SqlState);
        Assert.Contains(refusal.ConstraintName, keys);
    }
}
