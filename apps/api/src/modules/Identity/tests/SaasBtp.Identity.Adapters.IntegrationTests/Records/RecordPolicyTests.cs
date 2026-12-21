using Npgsql;
using static SaasBtp.Identity.Adapters.IntegrationTests.Records.RecordRows;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Records;

/// <summary>
/// What the database itself holds of the three record tables, for every connection of <c>saasbtp_identity</c>
/// (ADR-ARCH-050 decisions 3 to 5, ADR-ARCH-081; #288, Done when 3): no row is updated; no record younger than 2 years
/// by the database's clock, counted in UTC whatever the session's time zone, is deleted, nor a pending recovery's
/// record at any age; an assisted recovery's record is deleted whole, never one of its rows alone.
/// </summary>
public sealed class RecordPolicyTests(IdentityDatabase database)
{
    /// <summary>Session time zones whose offsets lie far apart; the form of the cutoff is checked apart, whatever the date.</summary>
    public static TheoryData<string> Zones => new("UTC", "Pacific/Kiritimati", "Pacific/Pago_Pago", "America/Asuncion", "Asia/Almaty");

    [Theory]
    [InlineData("dispute_records", "notice_id = notice_id")]
    [InlineData("assisted_requests", "requester_name = requester_name")]
    [InlineData("assisted_recovery_records", "requester_name = requester_name")]
    public async Task ADR_ARCH_050_Decision3_NoRowOfARecordIsUpdated(string table, string assignment)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            AsIdentityAsync(database, $"update identity.{table} set {assignment}"));

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task ADR_ARCH_081_ADisputeIsDeletedOnlyPastItsTwoYearsWhateverTheSessionsTimeZone(string zone)
    {
        var notice = await NoticeAsync(database);
        var inside = await DisputeAsync(database, notice, Inside);
        var past = await DisputeAsync(database, notice, Past);

        var deleted = await AsIdentityAsync(
            database, "delete from identity.dispute_records where id = any(@ids)", zone, ("ids", new[] { inside, past }));

        Assert.Equal(1, deleted);
        Assert.True(await HeldAsync(database, "dispute_records", inside));
        Assert.False(await HeldAsync(database, "dispute_records", past));
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task ADR_ARCH_081_AnAssistedRequestIsDeletedOnlyPastItsTwoYearsWhateverTheSessionsTimeZone(string zone)
    {
        var inside = await RequestAsync(database, Inside);
        var past = await RequestAsync(database, Past);

        var deleted = await AsIdentityAsync(
            database, "delete from identity.assisted_requests where id = any(@ids)", zone, ("ids", new[] { inside, past }));

        Assert.Equal(1, deleted);
        Assert.True(await HeldAsync(database, "assisted_requests", inside));
        Assert.False(await HeldAsync(database, "assisted_requests", past));
    }

    [Theory]
    [MemberData(nameof(Zones))]
    public async Task ADR_ARCH_081_AnAssistedRecordIsDeletedWholeOnlyPastItsOutcomesTwoYearsWhateverTheSessionsTimeZone(string zone)
    {
        var inside = await AssistedAsync(database, Inside);
        var past = await AssistedAsync(database, Past);

        var deleted = await AsIdentityAsync(
            database, "delete from identity.assisted_recovery_records where recovery_id = any(@ids)", zone, ("ids", new[] { inside, past }));

        Assert.Equal(2, deleted);
        Assert.Equal(["requested", "took_effect"], await EntriesAsync(database, inside));
        Assert.Empty(await EntriesAsync(database, past));
    }

    /// <summary>
    /// The zones above tell a UTC cutoff from a session-zone one only on the dates their offsets change: whatever today's
    /// date, each delete policy, as the database stores it, counts its 2 years on the UTC wall clock, the database's.
    /// </summary>
    [Theory]
    [InlineData("dispute_records")]
    [InlineData("assisted_requests")]
    [InlineData("assisted_recovery_records")]
    public async Task ADR_ARCH_081_EachDeletePolicyCountsItsTwoYearsInUtc(string table)
    {
        var qualifier = Assert.Single(await database.ReadAsSuperuserAsync(
            "select qual from pg_policies where schemaname = 'identity' and tablename = @table and cmd = 'DELETE'", ("table", table)));

        Assert.Matches(@"\(now\(\) AT TIME ZONE 'UTC'::text\) - '2 years'::interval\) AT TIME ZONE 'UTC'::text", qualifier);
        Assert.DoesNotContain("(now() -", qualifier, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADR_ARCH_050_Decision4_APendingRecoverysRecordIsNeverDeleted()
    {
        var pending = await AssistedAsync(database, outcomeAge: null, requestedAge: "10 years");

        var deleted = await AsIdentityAsync(
            database, "delete from identity.assisted_recovery_records where recovery_id = @id", parameters: ("id", pending));

        Assert.Equal(0, deleted);
        Assert.Equal(["requested"], await EntriesAsync(database, pending));
    }

    [Theory]
    [InlineData("requested")]
    [InlineData("took_effect")]
    public async Task ADR_ARCH_081_OneRowOfAFinishedRecordAloneCannotBeDeleted(string entry)
    {
        var recovery = await AssistedAsync(database, Past);

        var refused = await Assert.ThrowsAsync<PostgresException>(() => AsIdentityAsync(
            database,
            "delete from identity.assisted_recovery_records where recovery_id = @id and entry = @entry",
            parameters: [("id", recovery), ("entry", entry)]));

        Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, refused.SqlState);
        Assert.Equal(["requested", "took_effect"], await EntriesAsync(database, recovery));
    }

    [Fact]
    public async Task ADR_ARCH_081_AnOutcomeRowWithoutItsRequestedRowCannotCommit()
    {
        var recovery = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(database.Identity);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await InsertAssistedRowAsync(connection, transaction, recovery, "took_effect", "1 day");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(TestContext.Current.CancellationToken));

        Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, refused.SqlState);
        Assert.Empty(await EntriesAsync(database, recovery));
    }

    [Fact]
    public async Task ADR_ARCH_081_APendingRecoverysSingleRequestedRowCommits()
    {
        var pending = await AssistedAsync(database, outcomeAge: null, requestedAge: "1 day");

        Assert.Equal(["requested"], await EntriesAsync(database, pending));
    }

    [Fact]
    public async Task ADR_ARCH_081_TheRecordsTriggerFunctionIsSecurityInvokerAndNotExecutedByPublic()
    {
        var rows = await database.ReadAsSuperuserAsync("""
            select p.prosecdef || ':' || exists (
                select 1 from aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                where a.grantee = 0 and a.privilege_type = 'EXECUTE')
            from pg_proc p join pg_namespace n on n.oid = p.pronamespace
            where n.nspname = 'identity' and p.proname = 'assisted_recovery_record_kept_whole'
            """);

        Assert.Equal(["false:false"], rows);
    }
}
