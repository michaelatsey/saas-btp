using Npgsql;

namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql.IntegrationTests;

/// <summary>
/// The lock key of ADR-ARCH-054 decision 5: the first 8 bytes of a UUID, in the order of its text
/// form, read as a signed 64-bit integer.
/// </summary>
[Collection(PostgreSqlServerSuite.Name)]
public sealed class AdvisoryLockKeyTests(PostgreSqlServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Known UUIDs and their keys. The last 8 bytes never change the key.</summary>
    public static TheoryData<string, long> KnownKeys { get; } = new()
    {
        { "00000000-0000-0000-0000-000000000000", 0L },
        { "00000000-0000-0001-0000-000000000000", 1L },
        { "00000000-0000-0001-ffff-ffffffffffff", 1L },
        { "01234567-89ab-cdef-0123-456789abcdef", 0x0123456789abcdefL },
        { "7fffffff-ffff-ffff-0000-000000000000", long.MaxValue },
        { "80000000-0000-0000-ffff-ffffffffffff", long.MinValue },
        { "ffffffff-ffff-ffff-ffff-ffffffffffff", -1L },
        { "0193f3c1-7c2a-7d4e-9a51-3b1f6c2d8e01", 0x0193f3c17c2a7d4eL },
    };

    [Theory]
    [MemberData(nameof(KnownKeys))]
    public void TheKeyIsTheFirstEightBytesOfTheUuidReadAsASignedInteger(string uuid, long key) =>
        Assert.Equal(key, AdvisoryLockKey.FromUuid(Guid.Parse(uuid)));

    [Theory]
    [MemberData(nameof(KnownKeys))]
    public async Task PostgreSqlReadsTheSameKeyFromTheUuidsText(string uuid, long key)
    {
        // A SQL-side caller computing the key from the UUID's text gets the same value.
        await using var connection = new NpgsqlConnection(server.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "select ('x' || left(replace($1::text, '-', ''), 16))::bit(64)::bigint";
        command.Parameters.Add(new NpgsqlParameter { Value = Guid.Parse(uuid) });

        var read = (long)(await command.ExecuteScalarAsync(Ct))!;

        Assert.Equal(key, read);
        Assert.Equal(AdvisoryLockKey.FromUuid(Guid.Parse(uuid)), read);
    }
}
