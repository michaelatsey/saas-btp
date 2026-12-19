namespace SaasBtp.Identity.Features.Recoveries.TakeEffect;

/// <summary>What taking a due recovery's effect came to.</summary>
internal enum TakeRecoveryEffectOutcome
{
    /// <summary>It took effect (BP002-AC-36).</summary>
    TookEffect = 1,

    /// <summary>Its new contact's account has a profile: nothing changed, and the person is told (BP002-AC-50).</summary>
    DidNotTakeEffect = 2,

    /// <summary>It had already ended: nothing was done.</summary>
    AlreadyEnded = 3,

    /// <summary>What it read kept changing before its locks: nothing was written, and the next run takes it.</summary>
    Deferred = 4,
}
