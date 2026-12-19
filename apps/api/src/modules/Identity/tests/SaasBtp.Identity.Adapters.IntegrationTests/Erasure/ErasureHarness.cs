using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Erasure;

/// <summary>
/// The tests that run one of the scheduler's erasures (#406, ADR-ARCH-079): each job reads across whole tables the
/// other tests of the assembly write, so xUnit runs these alone, after the parallel collections, as it runs
/// <see cref="TurnstileTable"/>. Each test reads only the rows it seeded.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Erasures
{
    public const string Name = "erasures, whole tables";
}

/// <summary>The code challenges the erasure tests write and read: through the module's handlers, or as rows.</summary>
internal static class ChallengeRows
{
    public const string WrongCode = "00000000";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static string NewEmail() => $"awa.{Guid.NewGuid():N}@example.ci";

    /// <summary>Issues a code for <paramref name="writing"/> in a unit of work of its own.</summary>
    public static async Task<string> IssueAsync(ModuleServices module, string writing) =>
        await module.InUnitOfWorkAsync(async services =>
        {
            var outcome = services.GetRequiredService<IssueCodeHandler>().Handle(await HoldAsync(services, writing));
            await FlushAsync(services);
            return Assert.IsType<IssueCodeOutcome.Sent>(outcome).Code.Value;
        });

    /// <summary>Verifies <paramref name="entered"/> for <paramref name="writing"/> in a unit of work of its own.</summary>
    public static Task<VerifyCodeOutcome> VerifyAsync(ModuleServices module, string writing, string entered) =>
        module.InUnitOfWorkAsync(async services =>
        {
            var outcome = services.GetRequiredService<VerifyCodeHandler>().Handle(await HoldAsync(services, writing), entered);
            await FlushAsync(services);
            return outcome;
        });

    public static async Task<CodeChallenge> HoldAsync(IServiceProvider services, string writing) =>
        await services.GetRequiredService<ICodeChallengeRepository>()
            .HoldAsync(services.GetRequiredService<ContactReader>().Read(writing).Value, Token);

    public static async Task FlushAsync(IServiceProvider services) =>
        await services.GetRequiredService<ITransactionalUnitOfWork>().CommitAsync(Token);

    /// <summary>Writes the challenge of <paramref name="writing"/> as a row, committed.</summary>
    public static Task<int> InsertAsync(
        IdentityDatabase database, string writing, DateTimeOffset? sentAt = null, int failures = 0, DateTimeOffset? lockedUntil = null) =>
        IdentityDatabase.ExecuteAsync(
            database.Identity,
            """
            insert into identity.code_challenges
              (id, normalized_value, live_hash, live_sent_at, live_used, replaced_codes, consecutive_failures, locked_until, aggregate_version)
            values (@id, @value, @hash, @sent, @used, '[]'::jsonb, @failures, @locked, 1)
            """,
            ("id", Guid.CreateVersion7()),
            ("value", writing.ToUpperInvariant()),
            ("hash", sentAt is null ? null : "hash"),
            ("sent", sentAt),
            ("used", sentAt is null ? null : false),
            ("failures", failures),
            ("locked", lockedUntil));

    /// <summary>The failure count of the contact's challenge, or nothing when it has none.</summary>
    public static Task<List<string>> FailuresAsync(IdentityDatabase database, string writing) =>
        database.ReadAsSuperuserAsync(
            "select consecutive_failures::text from identity.code_challenges where normalized_value = @value", ("value", writing.ToUpperInvariant()));

    public static async Task<bool> ExistsAsync(IdentityDatabase database, string writing) =>
        (await FailuresAsync(database, writing)).Count == 1;
}
