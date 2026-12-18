using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// A pending self-service recovery written directly in PostgreSQL, for the tests of what it refuses (BP002-R12, #281):
/// the one place of these tests that names the columns of <c>identity.recoveries</c> and
/// <c>identity.recovery_removals</c>.
/// </summary>
internal static class PendingRecoveries
{
    /// <summary>
    /// Commits a recovery of <paramref name="person"/>'s account, requested now through the contact they signed in with,
    /// which removes the e-mail address <paramref name="removed"/>.
    /// </summary>
    /// <returns>The recovery's identifier.</returns>
    public static async Task<Guid> InsertAsync(Bench bench, Signed person, string removed)
    {
        var id = Guid.CreateVersion7(bench.Clock.Now);
        await bench.ExecuteAsync(
            """
            with requested as (
                insert into identity.recoveries
                    (id, account_id, kind, removes_factor, requester_session_id, requester_contact_normalized_value,
                     requested_at, due_at, created_at, created_by, aggregate_version)
                values (@id, @account, 'self_service', false, @session, @requester,
                        @now, @now + interval '7 days', @now, @account::text, 1)
                returning id)
            insert into identity.recovery_removals (id, recovery_id, kind, value, normalized_value)
            select @removal, id, 'email', @removed, @normalized from requested
            """,
            ("id", id),
            ("removal", Guid.CreateVersion7(bench.Clock.Now)),
            ("account", person.Account),
            ("session", person.Session.Session),
            ("requester", Normalized(person.Contact)),
            ("now", bench.Clock.Now),
            ("removed", removed),
            ("normalized", Normalized(removed)));
        return id;
    }

    /// <summary>Ends the recovery <paramref name="id"/> as cancelled: it is pending no more.</summary>
    public static Task EndAsync(Bench bench, Guid id) =>
        bench.ExecuteAsync(
            "update identity.recoveries set outcome = 'cancelled', ended_at = @now where id = @id", ("now", bench.Clock.Now), ("id", id));
}
