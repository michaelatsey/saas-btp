using MicroKit.Domain.ValueObjects.Common;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SaasBtp.Identity.Adapters.Persistence.Accounts;
using SaasBtp.Identity.Adapters.Persistence.CodeChallenges;
using SaasBtp.Identity.Adapters.Persistence.DailyCounts;
using SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses;
using SaasBtp.Identity.Adapters.Persistence.Disputes;
using SaasBtp.Identity.Adapters.Persistence.Factors;
using SaasBtp.Identity.Adapters.Persistence.Notices;
using SaasBtp.Identity.Adapters.Persistence.Recoveries;
using SaasBtp.Identity.Adapters.Persistence.TurnstileTokens;

namespace SaasBtp.Identity.Adapters.Persistence;

/// <summary>
/// The Identity module's database context, on the <c>identity</c> schema only (ADR-ARCH-034 §3,
/// ADR-ARCH-053): ASP.NET Core Identity's accounts, claims, logins, tokens and passkeys, and
/// OpenIddict's applications, authorizations, scopes and tokens, with <c>Guid</c> keys, and the
/// accounts' contacts (<see cref="ContactRecord"/>), the accepted Turnstile tokens
/// (<see cref="TurnstileTokenRecord"/>), the daily ceiling counts (<see cref="DailyCodeCountRecord"/>), the
/// code challenges (<see cref="CodeChallengeRecord"/>), the notices with their sends and daily counts
/// (<see cref="NoticeRecord"/>, <see cref="NoticeSendRecord"/>, <see cref="DailyNoticeCountRecord"/>) and their stop
/// secrets (<see cref="NoticeStopSecretRecord"/>), the recoveries with their removals and waits
/// (<see cref="RecoveryRecord"/>, <see cref="RecoveryRemovalRecord"/>, <see cref="RecoveryWaitRecord"/>), the assisted requests with
/// their recoveries' records and waits (<see cref="AssistedRequestRecord"/>, <see cref="AssistedRecoveryRecord"/>,
/// <see cref="AssistedRecoveryWaitRecord"/>), the disputes (<see cref="DisputeRecord"/>), and the
/// stronger factor with its codes, proofs and failed proofs (<see cref="FactorRecord"/>, <see cref="FactorCodeRecord"/>,
/// <see cref="FactorProofRecord"/>, <see cref="FactorFailureRecord"/>). It never
/// creates or alters the schema: the migration runner owns it, and <c>MappingMatchesMigratedSchema</c>
/// compares this mapping with what the runner migrated (ADR-ARCH-053 decision 2).
/// </summary>
/// <remarks>
/// <para>
/// It derives from Identity's <see cref="IdentityUserContext{TUser, TKey}"/>, which maps no role table:
/// the module registers <c>AddIdentityCore</c> without roles (ADR-ARCH-042 decision 2). Identity maps
/// the schema version its options name, version 3 here (passkeys, ADR-ARCH-050), read through the
/// context's application service provider; OpenIddict's four entities are added by
/// <c>UseOpenIddict&lt;Guid&gt;</c> on the model. Both libraries' names are then replaced by those of
/// the scripts (<see cref="StoreNames"/>).
/// </para>
/// <para>
/// It is registered through the copied provider without a subject (ADR-ARCH-053 decision 4): EF Core's
/// automatic transactions are disabled, and every command runs in a unit of work's transaction.
/// </para>
/// </remarks>
internal sealed class IdentityStoreDbContext(DbContextOptions<IdentityStoreDbContext> options)
    : IdentityUserContext<AccountUser, Guid>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.UseOpenIddict<Guid>();
        builder.HasDefaultSchema(StoreNames.Schema);

        // The creator sets the account's UUIDv7 (AccountUser); the database never generates it.
        builder.Entity<AccountUser>().Property(account => account.Id).ValueGeneratedNever();

        // The account's audit actors, MicroKit's Actor at most Actor.MaxLength long (0007); the creator
        // is required and the updater nullable, from AccountUser's types (0010).
        builder.Entity<AccountUser>().Property(account => account.CreatedBy).HasMaxLength(Actor.MaxLength);
        builder.Entity<AccountUser>().Property(account => account.UpdatedBy).HasMaxLength(Actor.MaxLength);

        builder.ApplyConfiguration(new ContactConfiguration());
        builder.ApplyConfiguration(new TurnstileTokenConfiguration());
        builder.ApplyConfiguration(new DailyCodeCountConfiguration());
        builder.ApplyConfiguration(new CodeChallengeConfiguration());
        builder.ApplyConfiguration(new NoticeConfiguration());
        builder.ApplyConfiguration(new NoticeSendConfiguration());
        builder.ApplyConfiguration(new DailyNoticeCountConfiguration());
        builder.ApplyConfiguration(new FactorConfiguration());
        builder.ApplyConfiguration(new FactorCodeConfiguration());
        builder.ApplyConfiguration(new FactorProofConfiguration());
        builder.ApplyConfiguration(new FactorFailureConfiguration());
        builder.ApplyConfiguration(new DeliveryStatusConfiguration());
        builder.ApplyConfiguration(new RecoveryConfiguration());
        builder.ApplyConfiguration(new RecoveryRemovalConfiguration());
        builder.ApplyConfiguration(new RecoveryWaitConfiguration());
        builder.ApplyConfiguration(new NoticeStopSecretConfiguration());
        builder.ApplyConfiguration(new NoticeStopConfiguration());
        builder.ApplyConfiguration(new AssistedRequestConfiguration());
        builder.ApplyConfiguration(new AssistedRecoveryConfiguration());
        builder.ApplyConfiguration(new AssistedRecoveryWaitConfiguration());
        builder.ApplyConfiguration(new DisputeConfiguration());

        StoreNames.Apply(builder);
    }
}
