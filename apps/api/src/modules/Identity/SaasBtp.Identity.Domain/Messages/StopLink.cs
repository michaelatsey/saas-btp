using MicroKit.Domain.ValueObjects;
using MicroKit.Result;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>
/// <c>{lien}</c>, the stop link of a pending recovery's notice (contract.md section 7, at most 50
/// characters): a page of the identity service, reachable without signing in (ADR-ARCH-049 decision
/// 3), which carries the notice's secret in its fragment, <c>/stop#&lt;secret&gt;</c>, so that a
/// browser never sends it in a request; it is never in a path, a query or a log (ADR-ARCH-057
/// decision 10).
/// </summary>
/// <remarks>
/// Accepted: the identity host's origin (<see cref="MessageSettings.IdentityOrigin"/>), the path
/// <c>/stop</c>, no query, and one fragment that is not empty; at most 50 characters; written exactly
/// in the canonical form the address parses to, so that no dot segment, default port, escaped
/// character or upper-case host takes room in the 50 characters or shows another path than the one
/// opened. Its alphabet is not restricted beyond that: an extension character of GSM-7 such as
/// <c>~</c> in the secret is counted as rendered. How the secret is drawn and written is the stop
/// page's, not this type's. <see cref="ToString"/> does not print the secret.
/// </remarks>
public sealed record StopLink : IValueObject
{
    /// <summary>The most characters of a stop link.</summary>
    public const int MaxLength = 50;

    private const string StopPath = "/stop";

    /// <summary>
    /// The most characters of the identity host's origin: what <see cref="MaxLength"/> leaves once the path, the
    /// <c>#</c> and the secret are written, so that a stop link can always be built (<see cref="MessageSettings"/>).
    /// </summary>
    public static readonly int MaxOriginLength = MaxLength - StopPath.Length - 1 - StopSecret.Length;

    private StopLink(string value) => Value = value;

    /// <summary>The link as sent, its secret included.</summary>
    public string Value { get; }

    /// <summary>Reads <paramref name="text"/> as a stop link of the identity host <paramref name="settings"/> name.</summary>
    /// <returns>The link, or <see cref="MessageErrors.InvalidStopLink"/>.</returns>
    public static Result<StopLink> Create(string? text, MessageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.IsAddressOnOrigin(text, MaxLength, StopPath, withFragment: true))
            return MessageErrors.InvalidStopLink;

        return new StopLink(text);
    }

    /// <summary>The link without its secret.</summary>
    public override string ToString() => Value[..(Value.IndexOf('#', StringComparison.Ordinal) + 1)] + "***";
}
