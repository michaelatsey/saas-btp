using Npgsql;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>
/// The tests of ADR-ARCH-032 §6 on the tables of <c>site</c>: the subject of a transaction, and what the policies admit
/// without one, with another one, or with a forged one. Each test first commits the three rows of a creation and confirms
/// that they exist, so that no assertion holds on an empty table.
/// </summary>
public sealed class SubjectTests(SiteDatabase database)
{
    [Fact]
    public async Task ADR_ARCH_032_NoRowWithoutASubjectOnAFreshConnection()
    {
        var (_, reference) = await CreatedAsync();

        // Outside the pool: a server session that never defined the setting.
        var unpooled = new NpgsqlConnectionStringBuilder(database.Api) { Pooling = false }.ConnectionString;
        await using var session = await Session.BeginAsync(unpooled, subject: null);

        Assert.Null(await session.ScalarAsync<string?>("select current_setting('app.user_id', true)"));
        Assert.Equal(Rows.None, await session.RowsAsync(reference));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADR_ARCH_032_ATransactionThatEndedLeavesNoSubjectToTheNextOne(bool committed)
    {
        var (company, reference) = await CreatedAsync();
        await using var connection = await OpenApiAsync();

        int process;
        await using (var session = await Session.OnAsync(connection, company.Owner.UserId))
        {
            process = await session.ScalarAsync<int>("select pg_backend_pid()");
            Assert.Equal(Rows.All, await session.RowsAsync(reference));
            await (committed ? session.CommitAsync() : session.RollbackAsync());
        }

        await using (var session = await Session.OnAsync(connection, subject: null))
        {
            Assert.Equal(process, await session.ScalarAsync<int>("select pg_backend_pid()"));
            Assert.Null(await session.ScalarAsync<string?>("select nullif(current_setting('app.user_id', true), '')"));
            Assert.Equal(Rows.None, await session.RowsAsync(reference));
            await Refusal.ByPolicyAsync(
                "creation_receipts", () => session.InsertReceiptAsync(Guid.CreateVersion7(), company.Owner.Actor));
        }
    }

    [Fact]
    public async Task ADR_ARCH_032_OnOneConnectionTheNextSubjectSeesNothingOfThePrevious()
    {
        var (first, ofTheFirst) = await CreatedAsync();
        var (next, ofTheNext) = await CreatedAsync();
        await using var connection = await OpenApiAsync();

        await using (var session = await Session.OnAsync(connection, first.Owner.UserId))
        {
            Assert.Equal(Rows.All, await session.RowsAsync(ofTheFirst));
            await session.CommitAsync();
        }

        await using (var session = await Session.OnAsync(connection, next.Owner.UserId))
        {
            Assert.Equal(Rows.None, await session.RowsAsync(ofTheFirst));
            Assert.Equal(Rows.All, await session.RowsAsync(ofTheNext));
        }
    }

    [Fact]
    public async Task ADR_ARCH_032_ASubjectThatIsNotAnIdentifierMakesTheStatementFail()
    {
        var (company, reference) = await CreatedAsync();
        Func<Session, Task>[] statements =
        [
            session => session.ExecuteAsync("select count(*) from site.sites where id = @id", ("id", reference)),
            session => session.ExecuteAsync("select count(*) from site.creation_receipts where site_id = @id", ("id", reference)),
            session => session.ExecuteAsync("select count(*) from site.creation_scopes where site_id = @id", ("id", reference)),
            session => session.InsertSiteAsync(Guid.CreateVersion7(), company.WorkspaceId, company.Owner.Actor),
            session => session.InsertReceiptAsync(Guid.CreateVersion7(), company.Owner.Actor),
            session => session.InsertScopeAsync(Guid.CreateVersion7(), company.WorkspaceId, company.Owner.Actor),
        ];

        foreach (var statement in statements)
        {
            await using var session = await Session.BeginRawAsync(database.Api, "not-a-uuid");
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => statement(session));
            Assert.Equal(PostgresErrorCodes.InvalidTextRepresentation, refusal.SqlState);
        }
    }

    [Fact]
    public async Task ADR_ARCH_032_NothingOfAWorkspaceTheSubjectHasNoAccessToIsReadOrWritten()
    {
        var (company, reference) = await CreatedAsync();
        var other = (await Company.FoundAsync(database)).Owner;
        await using var session = await database.AsAsync(other.UserId);

        Assert.Equal(Rows.None, await session.RowsAsync(reference));
        await Refusal.ByPolicyAsync("sites", () => session.InsertSiteAsync(Guid.CreateVersion7(), company.WorkspaceId, other.Actor));
    }

    /// <summary>Someone who may create in their own workspace takes a reference that another person used.</summary>
    [Fact]
    public async Task ADR_ARCH_032_AClaimOnAnExistingReferenceIsRefused()
    {
        var (_, reference) = await CreatedAsync();
        var claimant = await Company.FoundAsync(database);
        (string Key, Func<Session, Task> Claim)[] claims =
        [
            ("pk_creation_receipts", session => session.InsertReceiptAsync(reference, claimant.Owner.Actor)),
            ("pk_creation_scopes", session => session.InsertScopeAsync(reference, claimant.WorkspaceId, claimant.Owner.Actor)),
            ("pk_sites", session => session.InsertSiteAsync(reference, claimant.WorkspaceId, claimant.Owner.Actor)),
        ];

        foreach (var (key, claim) in claims)
        {
            await using var session = await database.AsAsync(claimant.Owner.UserId);
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => claim(session));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, refusal.SqlState);
            Assert.Equal(key, refusal.ConstraintName);
        }

        await using var after = await database.AsAsync(claimant.Owner.UserId);
        Assert.Equal(Rows.None, await after.RowsAsync(reference));
    }

    /// <summary>Not even with the author as subject: the policies apply to <c>saasbtp_api</c> alone.</summary>
    [Fact]
    public async Task ADR_ARCH_032_TheMigratorReadsNoRowThroughOwnershipAlone()
    {
        var (company, reference) = await CreatedAsync();

        foreach (var subject in new Guid?[] { null, company.Owner.UserId })
        {
            await using var session = await Session.BeginAsync(database.Migrator, subject);
            Assert.Equal(Rows.None, await session.RowsAsync(reference));
        }
    }

    /// <summary>A company whose owner created a site, the three rows confirmed.</summary>
    private async Task<(Company Company, Guid Reference)> CreatedAsync()
    {
        var company = await Company.FoundAsync(database);
        var reference = await company.CreateSiteAsync();
        Assert.Equal(Rows.All, await database.StoredAsync(reference));
        return (company, reference);
    }

    private async Task<NpgsqlConnection> OpenApiAsync()
    {
        var connection = new NpgsqlConnection(database.Api);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }
}
