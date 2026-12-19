using SaasBtp.Identity.Domain.Accounts;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Features.SignIn.WithCode;

/// <summary>What the person answered to the creation question (contract.md §3.1), if it was asked.</summary>
internal enum CreationAnswer
{
    /// <summary>The question was not asked yet.</summary>
    None,

    /// <summary>The person confirmed the creation.</summary>
    Confirm,

    /// <summary>The person declined the creation.</summary>
    Decline,
}

/// <summary>
/// What a code entered to sign in comes to: the rows of contract.md §3.1's table.
/// </summary>
internal abstract record SignInWithCodeOutcome
{
    private SignInWithCodeOutcome()
    {
    }

    /// <summary>The person is signed in: the code is used.</summary>
    /// <param name="Account">The account signed in to.</param>
    /// <param name="Contact">The contact signed in with, as the person entered it.</param>
    /// <param name="Created">Whether this sign-in created the account.</param>
    internal sealed record SignedIn(AccountId Account, Contact Contact, bool Created) : SignInWithCodeOutcome;

    /// <summary>No account holds the contact and the creation is not confirmed: nothing is created, the code is not used.</summary>
    internal sealed record CreationRequired : SignInWithCodeOutcome;

    /// <summary>The person declined the creation: nothing is created, the code is not used.</summary>
    internal sealed record Declined : SignInWithCodeOutcome;

    /// <summary>
    /// A pending recovery suspends the contact (BP002-R10): nobody is signed in, the code is not used, and the same code
    /// stops the recovery (<see cref="StopRecovery.StopRecoveryHandler"/>).
    /// </summary>
    internal sealed record Suspended : SignInWithCodeOutcome;

    /// <summary>A wrong or malformed code, or an unreadable contact.</summary>
    internal sealed record Wrong : SignInWithCodeOutcome;

    /// <summary>An expired, used or replaced code.</summary>
    internal sealed record Expired : SignInWithCodeOutcome;

    /// <summary>The contact is locked.</summary>
    /// <param name="RetryAt">The lock's end.</param>
    internal sealed record Locked(DateTimeOffset RetryAt) : SignInWithCodeOutcome;
}
