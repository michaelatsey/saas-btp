using System.Security.Cryptography;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Persistence.Accounts;

/// <summary>
/// The accounts on the module's context: the domain's <see cref="Account"/> translated to and from
/// Identity's user row (<see cref="AccountUser"/>, <c>identity.accounts</c>) and one
/// <see cref="ContactRecord"/> per contact (<c>identity.contacts</c>). It never saves: the unit of
/// work writes both in one transaction.
/// </summary>
/// <remarks>
/// <para>
/// The domain's account is not an EF Core entity: EF Core refuses to split Identity's user table
/// between the account's <see cref="AccountId"/> key and Identity's <see cref="Guid"/> key. Hence a
/// translating repository rather than MicroKit's <c>EfRepository</c>.
/// </para>
/// <para>
/// The Identity user is written as <c>UserManager.CreateAsync</c> shapes it, without its own save
/// (<c>CreateAsync</c> saves through the store, and the unit of work owns the save): a user name,
/// since Identity's validator refuses a blank one, which is the identifier and through which no
/// person signs in; a security stamp of 20 random bytes in base 32, as Identity's own; lockout as
/// Identity's options allow it for a new user.
/// </para>
/// </remarks>
internal sealed class AccountRepository(
    IdentityStoreDbContext context,
    ContactReader reader,
    ILookupNormalizer normalizer,
    IOptions<IdentityOptions> options) : IAccountRepository
{
    /// <inheritdoc />
    public async ValueTask<Account?> FindByContactAsync(Contact contact, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contact);

        return await ReadAsync(
            from held in context.Set<ContactRecord>().AsNoTracking()
            where held.NormalizedValue == contact.NormalizedValue
            join user in context.Users.AsNoTracking() on held.AccountId equals user.Id
            select user,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<Account?> FindAsync(AccountId account, CancellationToken cancellationToken = default) =>
        await ReadAsync(
            context.Users.AsNoTracking().Where(user => user.Id == account.Value), cancellationToken).ConfigureAwait(false);

    /// <summary>The one account of <paramref name="users"/> with every contact it holds, in one statement.</summary>
    private async Task<Account?> ReadAsync(IQueryable<AccountUser> users, CancellationToken cancellationToken)
    {
        var rows = await (
                from user in users
                join record in context.Set<ContactRecord>().AsNoTracking() on user.Id equals record.AccountId
                orderby record.ConfirmedAt, record.Id
                select new
                {
                    user.Id,
                    user.CreatedAt,
                    user.CreatedBy,
                    user.UpdatedAt,
                    user.UpdatedBy,
                    record.Kind,
                    record.Value,
                    record.NormalizedValue,
                    record.ConfirmedAt,
                })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        if (rows.Count == 0)
            return null;

        // Checked before the domain sees them: audit values this code never writes are stored data at
        // fault, not an argument (Account.Restore would otherwise refuse an update stamp earlier than
        // the creation with an ArgumentOutOfRangeException). The creation audit is never missing: the
        // schema requires it (0010).
        var account = rows[0];
        if (account.UpdatedAt.HasValue != account.UpdatedBy is not null
            || account.UpdatedAt < account.CreatedAt)
        {
            throw new InvalidOperationException($"The stored audit of account {account.Id} is not one this module writes.");
        }

        return Account.Restore(
            new AccountId(account.Id),
            account.CreatedAt,
            Actor.Restore(account.CreatedBy),
            account.UpdatedAt,
            account.UpdatedBy is null ? null : Actor.Restore(account.UpdatedBy),
            rows.Select(row => new AccountContact(reader.Restore(row.Kind, row.Value, row.NormalizedValue), row.ConfirmedAt)));
    }

    /// <inheritdoc />
    public async ValueTask<bool> HoldAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        EnsureInUnitOfWork();

        // Shared, as a sign-in reads the account's contacts and changes none: two sign-ins to one account
        // do not wait for each other, and a unit of work that changes them, under for update, excludes both.
        var held = await context.Database
            .SqlQuery<Guid>($"select id as \"Value\" from identity.accounts where id = {account.Value} for share")
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return held.Count == 1;
    }

    /// <inheritdoc />
    public async ValueTask<bool> HoldForChangeAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        EnsureInUnitOfWork();

        var held = await context.Database
            .SqlQuery<Guid>($"select id as \"Value\" from identity.accounts where id = {account.Value} for update")
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return held.Count == 1;
    }

    private void EnsureInUnitOfWork()
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("An account is held only in a unit of work's transaction.");
    }

    /// <inheritdoc />
    public ValueTask AddAsync(Account account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!account.IsNew)
            throw new ArgumentException("Only an account Account.Create returned is added: a rebuilt one is never inserted as new.", nameof(account));
        cancellationToken.ThrowIfCancellationRequested();

        var userName = account.Id.Value.ToString("D");
        context.Users.Add(new AccountUser
        {
            Id = account.Id.Value,
            UserName = userName,
            NormalizedUserName = normalizer.NormalizeName(userName),
            SecurityStamp = NewSecurityStamp(),
            LockoutEnabled = options.Value.Lockout.AllowedForNewUsers,
            CreatedAt = account.CreatedAt.ToUniversalTime(),
            CreatedBy = account.CreatedBy.Value,
            UpdatedAt = account.UpdatedAt?.ToUniversalTime(),
            UpdatedBy = account.UpdatedBy?.Value,
        });

        foreach (var held in account.Contacts)
        {
            context.Set<ContactRecord>().Add(new ContactRecord
            {
                Id = Guid.CreateVersion7(held.ConfirmedAt),
                AccountId = account.Id.Value,
                Kind = held.Contact.Kind,
                Value = held.Contact.Value,
                NormalizedValue = held.Contact.NormalizedValue,
                ConfirmedAt = held.ConfirmedAt.ToUniversalTime(),
            });
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask UpdateAsync(Account account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.IsNew)
            throw new ArgumentException("A new account is added with AddAsync, not updated.", nameof(account));
        EnsureInUnitOfWork();

        var user = await context.Users.SingleOrDefaultAsync(row => row.Id == account.Id.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The account {account.Id.Value} to update is not stored.");
        var stored = await context.Set<ContactRecord>()
            .Where(record => record.AccountId == account.Id.Value)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var storedValues = stored.Select(record => record.NormalizedValue).ToHashSet(StringComparer.Ordinal);

        // A contact the account no longer holds is deleted (#277): a removal, or the former contact of a change,
        // written with the change's other rows by the unit of work's one commit.
        var held = account.Contacts.Select(contact => contact.Contact.NormalizedValue).ToHashSet(StringComparer.Ordinal);
        context.Set<ContactRecord>().RemoveRange(stored.Where(record => !held.Contains(record.NormalizedValue)));

        foreach (var added in account.Contacts.Where(contact => !storedValues.Contains(contact.Contact.NormalizedValue)))
        {
            context.Set<ContactRecord>().Add(new ContactRecord
            {
                Id = Guid.CreateVersion7(added.ConfirmedAt),
                AccountId = account.Id.Value,
                Kind = added.Contact.Kind,
                Value = added.Contact.Value,
                NormalizedValue = added.Contact.NormalizedValue,
                ConfirmedAt = added.ConfirmedAt.ToUniversalTime(),
            });
        }

        user.UpdatedAt = account.UpdatedAt?.ToUniversalTime();
        user.UpdatedBy = account.UpdatedBy?.Value;
    }

    /// <inheritdoc />
    /// <remarks>
    /// One statement, run at once: the foreign keys of <c>identity.contacts</c>, <c>identity.factors</c> and the other
    /// tables of the account delete their rows with it (<c>on delete cascade</c>).
    /// </remarks>
    public async ValueTask EndAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        EnsureInUnitOfWork();

        var ended = await context.Database
            .ExecuteSqlInterpolatedAsync($"delete from identity.accounts where id = {account.Value}", cancellationToken).ConfigureAwait(false);
        if (ended != 1)
            throw new InvalidOperationException($"The account {account.Value} to end is not stored.");
    }

    /// <summary>
    /// 20 bytes of .NET's <see cref="RandomNumberGenerator"/> (ADR-ARCH-042 decision 2, "Random
    /// secrets") in base 32 (RFC 4648, no padding: 160 bits are 32 characters), the length and
    /// alphabet of the stamp Identity's <c>UserManager</c> generates.
    /// </summary>
    private static string NewSecurityStamp()
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        Span<byte> bytes = stackalloc byte[20];
        RandomNumberGenerator.Fill(bytes);

        Span<char> stamp = stackalloc char[32];
        for (var i = 0; i < stamp.Length; i++)
        {
            var bit = i * 5;
            var value = (bytes[bit / 8] << 8) | (bit / 8 + 1 < bytes.Length ? bytes[bit / 8 + 1] : 0);
            stamp[i] = Alphabet[(value >> (11 - bit % 8)) & 0x1F];
        }

        return new string(stamp);
    }
}
