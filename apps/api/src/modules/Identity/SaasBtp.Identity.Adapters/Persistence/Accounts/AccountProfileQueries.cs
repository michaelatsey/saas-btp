using MicroKit.Persistence.EntityFrameworkCore;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Accounts;

/// <summary>
/// <see cref="IAccountProfileQueries"/> through <c>access.account_has_profile</c>
/// (<c>0009__access__create_account_has_profile.sql</c>, ADR-ARCH-054 decision 1): the one statement of this module
/// that names schema <c>access</c>, and the one object of it <c>saasbtp_identity</c> may execute.
/// </summary>
internal sealed class AccountProfileQueries(IUnitOfWorkSqlQuery<IdentityStoreDbContext> sql) : IAccountProfileQueries
{
    /// <inheritdoc />
    public async Task<bool> ExistsAsync(AccountId account, CancellationToken cancellationToken)
    {
        var answer = await sql.SqlQueryAsync<bool>(
            $"""select access.account_has_profile({account.Value}) as "Value" """, cancellationToken).ConfigureAwait(false);
        return answer[0];
    }
}
