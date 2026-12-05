using System.Net;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The per-IP limit on code requests (ADR-ARCH-055 decision 4, ADR-ARCH-057 decision 7): at most
/// <see cref="Limit"/> code requests within any <see cref="Window"/> from one client address, in the
/// identity host's memory, its single instance.
/// </summary>
/// <remarks>
/// <para>
/// A code request endpoint calls <see cref="TryAcquire"/> once per request, with the client's address
/// as the host's pipeline settled it (the Forwarded Headers Middleware, ADR-ARCH-055 decision 7): after
/// Turnstile has accepted the token, so that a request Turnstile refuses takes no permit (ADR-ARCH-055
/// decisions 1 and 8, "nothing counted"); or first, for a code proving a contact the account already
/// holds, which carries no token (ADR-ARCH-057 decision 7). A permit granted stays counted for its
/// hour, whatever the request comes to afterwards.
/// </para>
/// <para>
/// It takes no contact, so its answer is the same for every contact (BP002-R2). The endpoint answers a
/// refusal 429 with <c>Retry-After</c> (ADR-ARCH-057 decision 6; #270).
/// </para>
/// </remarks>
internal interface IClientAddressLimit
{
    /// <summary>The most code requests counted within <see cref="Window"/> for one address.</summary>
    public const int Limit = 100;

    /// <summary>How long a counted request counts: one hour, rolling.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>
    /// Counts one code request from <paramref name="client"/>, unless <see cref="Limit"/> requests from
    /// it already count within the last <see cref="Window"/>.
    /// </summary>
    /// <param name="client">
    /// The client's address; an IPv4-mapped IPv6 address counts as its IPv4 address, and a request with
    /// no address counts against one key shared by every such request.
    /// </param>
    /// <returns>
    /// <see cref="AddressPermit.Granted"/>, the request counted; or <see cref="AddressPermit.Refused"/>,
    /// nothing counted, with the moment the oldest counted request leaves the window.
    /// </returns>
    AddressPermit TryAcquire(IPAddress? client);
}

/// <summary>What a client address's code request comes to under the per-IP limit.</summary>
internal abstract record AddressPermit
{
    private AddressPermit()
    {
    }

    /// <summary>The request is counted.</summary>
    internal sealed record Granted : AddressPermit
    {
        /// <summary>The one instance.</summary>
        public static readonly Granted Instance = new();

        private Granted()
        {
        }
    }

    /// <summary>The limit is reached: nothing is counted.</summary>
    /// <param name="RetryAt">When the oldest counted request leaves the hour, and a request is granted again.</param>
    internal sealed record Refused(DateTimeOffset RetryAt) : AddressPermit;
}
