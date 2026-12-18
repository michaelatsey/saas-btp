using System.Net;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The limit on code tries per client address, across contacts (ADR-ARCH-076): at most <see cref="Limit"/>
/// wrong contact codes counted within any <see cref="Window"/> from one client address, in the identity
/// host's memory, its single instance.
/// </summary>
/// <remarks>
/// <para>
/// A request that verifies contact codes reserves one place before it holds any challenge
/// (<see cref="TryReserve"/>), so that concurrent requests cannot pass the limit together; the place stands
/// for the request's wrong code, from the wrong code's instant (<see cref="Count"/>), or is freed
/// (<see cref="Free"/>) once the request's codes are verified with none counted (decision 4).
/// The request's scope does both through <see cref="Codes.Verify.CodeTries"/>.
/// </para>
/// <para>
/// It takes no contact, so its answer is the same for every contact (BP002-R2, contract.md §4). It is a count
/// of its own, apart from the per-IP limit on code requests (<see cref="IClientAddressLimit"/>, ADR-ARCH-055
/// decision 4): neither counts the other's events.
/// </para>
/// </remarks>
internal interface ICodeTryLimit
{
    /// <summary>The most wrong codes counted within <see cref="Window"/> for one address.</summary>
    public const int Limit = 100;

    /// <summary>How long a counted wrong code counts: one hour, rolling.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>
    /// Reserves one place for a request from <paramref name="client"/>, unless its wrong codes counted within the last
    /// <see cref="Window"/> and its requests in progress already take <see cref="Limit"/> places.
    /// </summary>
    /// <param name="client">
    /// The client's address; an IPv4-mapped IPv6 address counts as its IPv4 address, and a request with no
    /// address counts against one key shared by every such request.
    /// </param>
    /// <returns>
    /// <see cref="CodeTryReservation.Reserved"/>, the place taken until it is counted or freed; or
    /// <see cref="CodeTryReservation.Refused"/>, nothing taken, with the moment to retry at.
    /// </returns>
    CodeTryReservation TryReserve(IPAddress? client);

    /// <summary>
    /// Counts the request's wrong code in the place <see cref="TryReserve"/> took: from now on the place is the wrong
    /// code's, for the whole hour after it (decision 2).
    /// </summary>
    /// <param name="reservation">The place, counted once and never freed afterwards.</param>
    /// <exception cref="InvalidOperationException">The place was counted or freed already.</exception>
    void Count(CodeTryReservation.Reserved reservation);

    /// <summary>Frees a place <see cref="TryReserve"/> took, for a request that counted no wrong code.</summary>
    /// <param name="reservation">The place; freeing one that is no longer reserved does nothing.</param>
    void Free(CodeTryReservation.Reserved reservation);
}

/// <summary>What a client address's request comes to under the limit on code tries.</summary>
internal abstract record CodeTryReservation
{
    private CodeTryReservation()
    {
    }

    /// <summary>A place is taken for the request, this one instance until it is counted or freed.</summary>
    /// <param name="Key">The address the place counts against, as the limit keys it.</param>
    internal sealed record Reserved(IPAddress Key) : CodeTryReservation;

    /// <summary>The limit is reached: nothing is taken.</summary>
    /// <param name="RetryAt">
    /// When the oldest counted wrong code leaves the hour; an hour from now when none is counted, requests in progress
    /// taking every place, although one of them may give its place back sooner.
    /// </param>
    internal sealed record Refused(DateTimeOffset RetryAt) : CodeTryReservation;
}
