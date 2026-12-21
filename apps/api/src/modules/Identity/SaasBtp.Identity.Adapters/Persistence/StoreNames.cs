using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;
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
/// The names of the tables in schema <c>identity</c>: those of
/// <c>0005__identity__create_store_tables.sql</c>, of the accounts' contacts
/// (<c>0007__identity__create_contacts_and_account_audit.sql</c>), of the accepted Turnstile tokens
/// (<c>0008__identity__create_turnstile_tokens.sql</c>), of the daily ceiling counts
/// (<c>0011__identity__create_daily_code_counts.sql</c>), of the code challenges
/// (<c>0012__identity__create_code_challenges.sql</c>), of the notices, their sends and their daily
/// counts (<c>0013__identity__create_notices.sql</c>), of the stronger factor and its codes
/// (<c>0014__identity__create_factor.sql</c>), of its proofs and failed proofs
/// (<c>0015__identity__create_factor_proofs.sql</c>), of the providers' delivery statuses
/// (<c>0016__identity__create_delivery_statuses.sql</c>), of the recoveries, their removals, their waits
/// and their notices' stop secrets (<c>0017__identity__create_recoveries.sql</c>), of those notices' stop tries
/// (<c>0018__identity__create_notice_stops.sql</c>) and of the assisted requests, their recoveries' records and their waits
/// (<c>0019__identity__create_assisted_recoveries.sql</c>), in <c>sql.md</c>'s conventions. ASP.NET Core
/// Identity and OpenIddict map their entities under names of their own (<c>AspNetUsers</c>,
/// <c>OpenIddictTokens</c>, PascalCase columns); this renames each table explicitly, and derives
/// every column, key, foreign key and index name from it, so that a column the libraries add is
/// named the same way and reported by <c>MappingMatchesMigratedSchema</c> when no script adds it.
/// </summary>
/// <remarks>
/// Only names change: the types, lengths, nullability and keys stay as the libraries map them, which
/// the scripts reproduce (ADR-ARCH-053 decision 2, Consequences). The passkey's data is an owned type
/// stored as JSON: its container column is named <c>data</c>, and the property names inside the
/// document stay as Identity sets them, since EF Core names no column for them.
/// </remarks>
internal static class StoreNames
{
    /// <summary>The Identity module's one schema (ADR-ARCH-042 decision 1, ADR-ARCH-053).</summary>
    public const string Schema = "identity";

    /// <summary>The passkey data's JSON column.</summary>
    public const string PasskeyDataColumn = "data";

    /// <summary>Each entity's table.</summary>
    private static readonly Dictionary<Type, string> Tables = new()
    {
        [typeof(AccountUser)] = "accounts",
        [typeof(IdentityUserClaim<Guid>)] = "account_claims",
        [typeof(IdentityUserLogin<Guid>)] = "account_logins",
        [typeof(IdentityUserToken<Guid>)] = "account_tokens",
        [typeof(IdentityUserPasskey<Guid>)] = "account_passkeys",
        [typeof(OpenIddictEntityFrameworkCoreApplication<Guid>)] = "applications",
        [typeof(OpenIddictEntityFrameworkCoreAuthorization<Guid>)] = "authorizations",
        [typeof(OpenIddictEntityFrameworkCoreScope<Guid>)] = "scopes",
        [typeof(OpenIddictEntityFrameworkCoreToken<Guid>)] = "tokens",
        [typeof(ContactRecord)] = "contacts",
        [typeof(TurnstileTokenRecord)] = "turnstile_tokens",
        [typeof(DailyCodeCountRecord)] = "daily_code_counts",
        [typeof(CodeChallengeRecord)] = "code_challenges",
        [typeof(NoticeRecord)] = "notices",
        [typeof(NoticeSendRecord)] = "notice_sends",
        [typeof(DailyNoticeCountRecord)] = "daily_notice_counts",
        [typeof(FactorRecord)] = "factors",
        [typeof(FactorCodeRecord)] = "factor_codes",
        [typeof(FactorProofRecord)] = "factor_proofs",
        [typeof(FactorFailureRecord)] = "factor_failures",
        [typeof(DeliveryStatusRecord)] = "delivery_statuses",
        [typeof(RecoveryRecord)] = "recoveries",
        [typeof(RecoveryRemovalRecord)] = "recovery_removals",
        [typeof(RecoveryWaitRecord)] = "recovery_waits",
        [typeof(NoticeStopSecretRecord)] = "notice_stop_secrets",
        [typeof(NoticeStopRecord)] = "notice_stops",
        [typeof(AssistedRequestRecord)] = "assisted_requests",
        [typeof(AssistedRecoveryRecord)] = "assisted_recovery_records",
        [typeof(AssistedRecoveryWaitRecord)] = "assisted_recovery_waits",
        [typeof(DisputeRecord)] = "dispute_records",
    };

    /// <summary>
    /// Renames every entity the libraries mapped on <paramref name="builder"/>, and fails on one this
    /// file does not name: a new store entity gets its table here and in a script.
    /// </summary>
    public static void Apply(ModelBuilder builder)
    {
        var entities = builder.Model.GetEntityTypes().ToList();

        foreach (var entity in entities.Where(entity => !entity.IsMappedToJson()))
        {
            var table = Tables.TryGetValue(entity.ClrType, out var name)
                ? name
                : throw new InvalidOperationException($"The store entity {entity.ClrType} has no table in StoreNames.");
            entity.SetTableName(table);
            entity.SetSchema(Schema);

            foreach (var property in entity.GetDeclaredProperties())
            {
                property.SetColumnName(SnakeCase(property.Name));
            }

            entity.FindPrimaryKey()?.SetName($"pk_{table}");

            foreach (var foreignKey in entity.GetDeclaredForeignKeys().Where(key => !key.IsOwnership))
            {
                foreignKey.SetConstraintName($"fk_{table}__{Tables[foreignKey.PrincipalEntityType.ClrType]}");
            }

            foreach (var index in entity.GetDeclaredIndexes())
            {
                var columns = string.Join('_', index.Properties.Select(property => SnakeCase(property.Name)));
                index.SetDatabaseName($"{(index.IsUnique ? "ux" : "ix")}_{table}__{columns}");
            }
        }

        foreach (var document in entities.Where(entity => entity.IsMappedToJson() && entity.IsOwned()))
        {
            document.SetContainerColumnName(PasskeyDataColumn);
        }
    }

    /// <summary><c>NormalizedUserName</c> as <c>normalized_user_name</c>.</summary>
    private static string SnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var character = name[i];
            if (char.IsUpper(character)
                && i > 0
                && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }
}
