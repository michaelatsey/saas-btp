using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.StopPage;

/// <summary>What a post of the stop page comes to (contract.md §3.3; #284).</summary>
internal abstract record StopPageAnswer
{
    private StopPageAnswer()
    {
    }

    /// <summary>The state of the notice a secret names, or of none: the three answers every post shares.</summary>
    public static StopPageAnswer Of(StopNotice? notice) => notice switch
    {
        { Pending: true } => new Pending(notice.RemovesFactor),
        { TookEffectAt: { } at } => new TookEffect(at),
        _ => new NothingToStop(),
    };

    /// <summary>The recovery is pending and can be stopped.</summary>
    /// <param name="AcceptsFactorCode">Whether a code of the stronger factor stops it too: it removes that factor.</param>
    internal sealed record Pending(bool AcceptsFactorCode) : StopPageAnswer;

    /// <summary>The recovery has taken effect (ADR-ARCH-049 decision 6, ADR-ARCH-057 decision 10).</summary>
    /// <param name="At">When.</param>
    internal sealed record TookEffect(DateTimeOffset At) : StopPageAnswer;

    /// <summary>Any other secret: unknown, or of a recovery stopped, cancelled or ended without effect.</summary>
    internal sealed record NothingToStop : StopPageAnswer;

    /// <summary>A provider accepted the stop code.</summary>
    internal sealed record CodeSent : StopPageAnswer;

    /// <summary>The stop code was not sent, or may not have been.</summary>
    internal sealed record CodeNotSent : StopPageAnswer;

    /// <summary>A code was asked before the notice's next one is allowed.</summary>
    /// <param name="RetryAt">From when it is.</param>
    internal sealed record TooSoon(DateTimeOffset RetryAt) : StopPageAnswer;

    /// <summary>The recovery is stopped.</summary>
    internal sealed record Stopped : StopPageAnswer;

    /// <summary>The stop code or the factor code is not the right one.</summary>
    internal sealed record WrongCode : StopPageAnswer;

    /// <summary>The stop code is expired, void or replaced, or none was sent.</summary>
    internal sealed record ExpiredCode : StopPageAnswer;

    /// <summary>The factor's path waits after its wrong codes (ADR-ARCH-049 decision 4).</summary>
    /// <param name="RetryAt">From when a factor code may be tried again.</param>
    internal sealed record FactorWaits(DateTimeOffset RetryAt) : StopPageAnswer;
}
