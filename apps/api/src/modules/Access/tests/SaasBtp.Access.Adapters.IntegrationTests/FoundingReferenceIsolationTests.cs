using Npgsql;

namespace SaasBtp.Access.Adapters.IntegrationTests;

/// <summary>
/// The policies and keys of <c>access.founding_references</c> (contract.md §5), read as <c>saasbtp_api</c>: an account
/// sees and records its own rows only, before and after it has a profile, and none is ever changed.
/// </summary>
public sealed class FoundingReferenceIsolationTests(AccessDatabase database)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_25_AnAccountSeesAndRecordsItsOwnRowsOnly(bool hasProfile)
    {
        var person = await PersonAsync(hasProfile);
        var other = await PersonAsync(hasProfile);
        var (own, theirs) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await RecordAsync(own, person, rank: 2);
        await RecordAsync(theirs, other, rank: 2);

        await using (var session = await database.AsAsync(person))
        {
            Assert.Equal(1L, await session.CountAsync("select count(*) from access.founding_references where id = @id", ("id", own)));
            Assert.Equal(0L, await session.CountAsync(
                "select count(*) from access.founding_references where user_id <> @person", ("person", person)));
        }

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Session.RefusalAsync(
            database.Api, person, session => session.InsertFoundingReferenceAsync(Guid.CreateVersion7(), other, 3, returning: false)));
    }

    [Fact]
    public async Task BP001_AC_25_WithoutASubjectNoRowIsSeenNorRecorded()
    {
        var person = Guid.NewGuid();
        await RecordAsync(Guid.CreateVersion7(), person);
        await using var session = await database.AsAsync(null);

        Assert.Equal(0L, await session.CountAsync("select count(*) from access.founding_references"));
        var refusal = await Assert.ThrowsAsync<PostgresException>(
            () => session.InsertFoundingReferenceAsync(Guid.CreateVersion7(), person, 2, returning: false));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
    }

    [Theory]
    [InlineData("update access.founding_references set rank = 2")]
    [InlineData("delete from access.founding_references")]
    public async Task BP001_AC_25_ARecordedReferenceIsNeverChangedNorRemoved(string statement)
    {
        var person = Guid.NewGuid();
        await RecordAsync(Guid.CreateVersion7(), person);

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Session.RefusalAsync(
            database.Api, person, session => session.ExecuteAsync(statement)));
    }

    [Fact]
    public async Task BP001_AC_25_ARankIsRecordedOnceForAnAccountAndStartsAt1()
    {
        var person = Guid.NewGuid();
        await RecordAsync(Guid.CreateVersion7(), person);

        Assert.Equal(PostgresErrorCodes.UniqueViolation, await Session.RefusalAsync(
            database.Api, person, session => session.InsertFoundingReferenceAsync(Guid.CreateVersion7(), person, 1)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await Session.RefusalAsync(
            database.Api, person, session => session.InsertFoundingReferenceAsync(Guid.CreateVersion7(), person, 0)));
    }

    private async Task<Guid> PersonAsync(bool hasProfile) =>
        hasProfile ? (await Founding.CommitAsync(database)).UserId : Guid.NewGuid();

    private async Task RecordAsync(Guid reference, Guid person, int rank = 1)
    {
        await using var session = await database.AsAsync(person);
        await session.InsertFoundingReferenceAsync(reference, person, rank);
        await session.CommitAsync();
    }
}
