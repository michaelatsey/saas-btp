namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>Who reads a site, and who reads the two records of its creation (contract.md BP-006 §5).</summary>
public sealed class ReadingTests(SiteDatabase database)
{
    [Fact]
    public async Task Design167_V1_TheAuthorReadsTheThreeRowsAndAnotherPersonReadsNeitherRecord()
    {
        var company = await Company.FoundAsync(database);
        var participant = await company.AddParticipantAsync();
        var stranger = (await Company.FoundAsync(database)).Owner;
        var reference = await company.CreateSiteAsync();

        Assert.Equal(Rows.All, await ReadAsync(company.Owner.UserId, reference));
        Assert.Equal(new Rows(1, 0, 0), await ReadAsync(participant.UserId, reference));
        Assert.Equal(Rows.None, await ReadAsync(stranger.UserId, reference));
        Assert.Equal(Rows.None, await ReadAsync(null, reference));
    }

    [Fact]
    public async Task Design167_V1_OnceTheirAccessHasEndedAnAuthorReadsTheirReceiptAlone()
    {
        var company = await Company.FoundAsync(database);
        var participant = await company.AddParticipantAsync();
        var reference = await company.CreateSiteAsync();

        await company.EndAccessAsync(company.Owner);

        Assert.Equal(new Rows(0, 1, 0), await ReadAsync(company.Owner.UserId, reference));
        Assert.Equal(new Rows(1, 0, 0), await ReadAsync(participant.UserId, reference));
        Assert.Equal(Rows.All, await database.StoredAsync(reference));
    }

    /// <summary>
    /// The body of <c>site.may_read_site</c> alone is replaced, in a transaction that is rolled back: the sites read
    /// follow it, and the records stay with their author.
    /// </summary>
    [Fact]
    public async Task INV_ACCESS_18_ChangingTheOneFunctionChangesWhichSitesAreRead()
    {
        var company = await Company.FoundAsync(database);
        var participant = await company.AddParticipantAsync();
        var stranger = (await Company.FoundAsync(database)).Owner;
        var (first, second) = (await company.CreateSiteAsync(), await company.CreateSiteAsync());
        var nobody = MayReadSite("false");
        var everybodyTheFirst = MayReadSite($"may_read_site.site_id = '{first}'");

        Assert.Equal(new Rows(0, 1, 1), await ReadAsync(company.Owner.UserId, first, nobody));
        Assert.Equal(Rows.None, await ReadAsync(participant.UserId, first, nobody));

        Assert.Equal(Rows.All, await ReadAsync(company.Owner.UserId, first, everybodyTheFirst));
        Assert.Equal(new Rows(0, 1, 1), await ReadAsync(company.Owner.UserId, second, everybodyTheFirst));
        Assert.Equal(new Rows(1, 0, 0), await ReadAsync(participant.UserId, first, everybodyTheFirst));
        Assert.Equal(Rows.None, await ReadAsync(participant.UserId, second, everybodyTheFirst));
        Assert.Equal(new Rows(1, 0, 0), await ReadAsync(stranger.UserId, first, everybodyTheFirst));
    }

    /// <summary>The records hold the reference, its author and, for the scope, the workspace: nothing of the site.</summary>
    [Fact]
    public async Task INV_ACCESS_18_TheTwoRecordsShowNothingOfASite() =>
        Assert.Equal(
            [
                "creation_receipts.created_by", "creation_receipts.site_id",
                "creation_scopes.created_by", "creation_scopes.site_id", "creation_scopes.workspace_id",
            ],
            await database.ReadAsync("""
                select c.relname || '.' || a.attname
                from pg_attribute a
                join pg_class c on c.oid = a.attrelid
                where c.relnamespace = 'site'::regnamespace and c.relname in ('creation_receipts', 'creation_scopes')
                  and a.attnum > 0 and not a.attisdropped
                order by 1
                """));

    /// <summary>A replacement of the function that keeps its signature, with <paramref name="rule"/> as its answer.</summary>
    internal static string MayReadSite(string rule) => $"""
        create or replace function site.may_read_site(workspace_id uuid, site_id uuid)
        returns boolean language sql stable security invoker set search_path = ''
        as $$ select {rule} $$
        """;

    private async Task<Rows> ReadAsync(Guid? subject, Guid reference, string? change = null)
    {
        await using var session = change is null
            ? await database.AsAsync(subject)
            : await database.AfterAsync(change, subject);
        return await session.RowsAsync(reference);
    }
}
