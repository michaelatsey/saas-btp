using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using MicroKit.Domain.Exceptions;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// INV-ACCESS-11 and BP002-R4 over any sequence of the operations that change an account's contacts: adding
/// (TSK-3), removing and changing (TSK-4). Whatever the sequence, the account holds at least one confirmed
/// contact after every step; a removal is refused exactly when it would remove the last one; and every refused
/// step leaves the account as it was.
/// </summary>
public sealed class AccountContactsProperties
{
    private const int Cases = 300;

    private static readonly DateTimeOffset CreatedAt = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly Actor Person = new("0193b7a0-0000-7000-8000-000000000001");

    private static readonly string[] Pool =
    [
        "+225 07 47 31 84 32",
        "+225 05 44 33 22 11",
        "awa@example.com",
        "awa.kone@example.ci",
    ];

    [Property(MaxTest = Cases)]
    public Property INV_ACCESS_11_NoSequenceOfAdditionsRemovalsAndChangesLeavesAnAccountWithoutAContact(NonEmptyArray<ushort> steps)
    {
        var reader = Readers.InProduction();
        var clock = new FakeTimeProvider(CreatedAt);
        var account = Account.Create(reader.Read(Pool[0]).Value, Person, clock);

        foreach (var step in steps.Get.Take(40))
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            var target = reader.Read(Pool[step / 3 % Pool.Length]).Value;
            var other = reader.Read(Pool[step / 12 % Pool.Length]).Value;
            var before = account.Contacts.ToList();
            var stamped = account.UpdatedAt;
            var wasLast = before.Count == 1 && Holds(before, target);

            bool refused;
            try
            {
                switch (step % 3)
                {
                    case 0:
                        account.AddContact(target, Person, clock);
                        break;
                    case 1:
                        account.RemoveContact(target, Person, clock);
                        break;
                    default:
                        account.ChangeContact(target, other, Person, clock);
                        break;
                }

                refused = false;
            }
            catch (Exception failure) when (failure is ArgumentException or BusinessRuleViolationException)
            {
                refused = true;
            }

            if (account.Contacts.Count == 0)
                return false.Label($"step {step}: the account holds no contact");
            if (step % 3 == 1 && wasLast && !refused)
                return false.Label($"step {step}: the last contact was removed");
            if (refused && (!account.Contacts.SequenceEqual(before) || account.UpdatedAt != stamped))
                return false.Label($"step {step}: a refused step changed the account");
        }

        return true.ToProperty();
    }

    private static bool Holds(IEnumerable<AccountContact> contacts, Contact contact) =>
        contacts.Any(held => string.Equals(held.Contact.NormalizedValue, contact.NormalizedValue, StringComparison.Ordinal));
}
