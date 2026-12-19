using MicroKit.Persistence.Abstractions;
using MicroKit.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Persistence.Accounts;

/// <summary>The account a sign-in settles on, in the caller's unit of work, on savepoints of its transaction (#482).</summary>
/// <remarks>
/// <para>
/// A row is held behind a savepoint, and let go by rolling back to it: PostgreSQL releases the locks taken since a
/// savepoint when it is rolled back to, and keeps the earlier ones, the code challenge's among them. The savepoint stays
/// valid and is released with the transaction.
/// </para>
/// <para>
/// EF Core sets a savepoint of its own before a save in an open transaction and rolls back to it when the save fails, so
/// the transaction goes on after the contacts' unique key refused an account. The refused records are still tracked as
/// added: they alone are detached, so that the unit of work's next flush writes its other changes, the code challenge's
/// among them, without them.
/// </para>
/// </remarks>
internal sealed class SignInAccountStore(
    IAccountRepository accounts, ITransactionalUnitOfWork unitOfWork, IdentityStoreDbContext context) : ISignInAccountStore
{
    private const string BeforeHold = "sign_in_account";

    /// <inheritdoc />
    public async ValueTask<bool> HoldAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        await Transaction.CreateSavepointAsync(BeforeHold, cancellationToken).ConfigureAwait(false);
        return await accounts.HoldAsync(account, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask LetGoAsync(CancellationToken cancellationToken = default) =>
        await Transaction.RollbackToSavepointAsync(BeforeHold, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask<bool> TryCreateAsync(Account account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        _ = Transaction;

        await accounts.AddAsync(account, cancellationToken).ConfigureAwait(false);
        try
        {
            await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PersistenceException failure) when (TakenContact.IsCauseOf(failure))
        {
            foreach (var contact in context.ChangeTracker.Entries<ContactRecord>().Where(entry => entry.Entity.AccountId == account.Id.Value).ToList())
                contact.State = EntityState.Detached;
            foreach (var user in context.ChangeTracker.Entries<AccountUser>().Where(entry => entry.Entity.Id == account.Id.Value).ToList())
                user.State = EntityState.Detached;
            return false;
        }
    }

    private IDbContextTransaction Transaction =>
        context.Database.CurrentTransaction
        ?? throw new InvalidOperationException("A sign-in settles on an account only in a unit of work's transaction.");
}
