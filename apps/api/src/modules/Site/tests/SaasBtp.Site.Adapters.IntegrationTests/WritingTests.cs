using Npgsql;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>What the database alone refuses of a site and of the two records of its creation (docs/domain/site.md).</summary>
public sealed class WritingTests(SiteDatabase database)
{
    public static readonly TheoryData<string> Tables = new("sites", "creation_receipts", "creation_scopes");

    [Fact]
    public async Task INV_SITE_01_ASiteWithoutAWorkspaceIsRefused()
    {
        var company = await Company.FoundAsync(database);
        await using (var session = await database.AsAsync(company.Owner.UserId))
        {
            await Refusal.ByPolicyAsync("sites", () => session.InsertSiteAsync(Guid.CreateVersion7(), null, company.Owner.Actor));
        }

        // Whoever writes it: the column admits no null.
        await using var superuser = await database.AsSuperuserAsync();
        var refusal = await Assert.ThrowsAsync<PostgresException>(
            () => superuser.InsertSiteAsync(Guid.CreateVersion7(), null, company.Owner.Actor));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, refusal.SqlState);
        Assert.Equal("workspace_id", refusal.ColumnName);
    }

    [Theory]
    [InlineData("finished")]
    [InlineData("InProgress")]
    [InlineData("")]
    public async Task INV_SITE_02_AnyOtherFirstStateIsRefused(string state)
    {
        var company = await Company.FoundAsync(database);
        await using var session = await database.AsAsync(company.Owner.UserId);

        var refusal = await Assert.ThrowsAsync<PostgresException>(
            () => session.InsertSiteAsync(Guid.CreateVersion7(), company.WorkspaceId, company.Owner.Actor, state));

        Assert.Equal(PostgresErrorCodes.CheckViolation, refusal.SqlState);
        Assert.Equal("ck_sites__state", refusal.ConstraintName);
    }

    /// <summary>Another person of the workspace, and the subject written in another form than the domain's.</summary>
    [Theory]
    [MemberData(nameof(Tables))]
    public async Task INV_SITE_03_ARowWhoseCreatorIsNotTheSubjectIsRefused(string table)
    {
        var company = await Company.FoundAsync(database);
        var other = await company.AddParticipantAsync();
        foreach (var createdBy in new[] { other.Actor, company.Owner.UserId.ToString("N"), $"{company.Owner.Actor} " })
        {
            await using var session = await database.AsAsync(company.Owner.UserId);
            await Refusal.ByPolicyAsync(table, () => InsertAsync(session, table, company.WorkspaceId, createdBy));
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public async Task INV_SITE_03_WithoutASubjectNoRowIsAdmitted(string table)
    {
        var company = await Company.FoundAsync(database);
        await using var session = await database.AsAsync(null);

        await Refusal.ByPolicyAsync(table, () => InsertAsync(session, table, company.WorkspaceId, company.Owner.Actor));
    }

    [Theory]
    [InlineData("sites", "update site.sites set name = 'x' where id = @id")]
    [InlineData("sites", "update site.sites set workspace_id = gen_random_uuid() where id = @id")]
    [InlineData("sites", "delete from site.sites where id = @id")]
    [InlineData("creation_receipts", "update site.creation_receipts set created_by = 'x' where site_id = @id")]
    [InlineData("creation_receipts", "delete from site.creation_receipts where site_id = @id")]
    [InlineData("creation_scopes", "update site.creation_scopes set workspace_id = gen_random_uuid() where site_id = @id")]
    [InlineData("creation_scopes", "delete from site.creation_scopes where site_id = @id")]
    public async Task INV_SITE_01_INV_SITE_03_NoRowCanBeChangedNorRemoved(string table, string statement)
    {
        var company = await Company.FoundAsync(database);
        var reference = await company.CreateSiteAsync();

        // The API holds no such grant.
        await using (var session = await database.AsAsync(company.Owner.UserId))
        {
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => session.ExecuteAsync(statement, ("id", reference)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
            Assert.Equal($"permission denied for table {table}", refusal.MessageText);
        }

        // With the grant, no policy admits a row that its author reads.
        await using (var granted = await database.AfterAsync($"grant update, delete on site.{table} to saasbtp_api", company.Owner.UserId))
        {
            Assert.Equal(Rows.All, await granted.RowsAsync(reference));
            Assert.Equal(0, await granted.ExecuteAsync(statement, ("id", reference)));
        }

        Assert.Equal(Rows.All, await database.StoredAsync(reference));
    }

    private static Task InsertAsync(Session session, string table, Guid workspace, string createdBy) => table switch
    {
        "sites" => session.InsertSiteAsync(Guid.CreateVersion7(), workspace, createdBy),
        "creation_receipts" => session.InsertReceiptAsync(Guid.CreateVersion7(), createdBy),
        "creation_scopes" => session.InsertScopeAsync(Guid.CreateVersion7(), workspace, createdBy),
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Unknown table."),
    };
}
