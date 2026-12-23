using System.Net;
using System.Net.Sockets;

namespace SaasBtp.Identity.ClientAddress;

/// <summary>
/// The identity host's proxy (ADR-ARCH-084 decision 2): <c>ClientAddress__KnownProxy</c>, the one IP
/// address of the reverse proxy in front of the host, a setting and not a secret. Only a request from that
/// address may tell the client's address in <c>X-Forwarded-For</c> and the scheme in
/// <c>X-Forwarded-Proto</c> (ADR-ARCH-085).
/// </summary>
internal sealed class ClientAddressOptions
{
    public const string Section = "ClientAddress";

    public const string RequiredRule =
        "ClientAddress:KnownProxy must be set outside Development: the IP address of the proxy in front of the identity host.";

    public const string AddressRule = "ClientAddress:KnownProxy must be one IP address, the proxy's.";

    public string? KnownProxy { get; set; }

    /// <summary>Whether no proxy is set.</summary>
    public bool IsUnset => string.IsNullOrWhiteSpace(KnownProxy);

    /// <summary>The proxy's address, or null when unset or not one IP address written in full.</summary>
    public IPAddress? Proxy => IsUnset ? null : ReadAddress(KnownProxy);

    /// <summary>
    /// The address <paramref name="text"/> writes in full, or null: an IPv4 address as four dotted decimal
    /// numbers, read back exactly as written, an IPv6 address with its colons.
    /// <see cref="IPAddress.TryParse(string?, out IPAddress?)"/> alone would also read a single number or a
    /// shortened IPv4 form as an address, and a part with a leading zero as octal (<c>010.0.0.2</c> as
    /// 8.0.0.2), another machine.
    /// </summary>
    public static IPAddress? ReadAddress(string? text) =>
        IPAddress.TryParse(text, out var address)
        && (address.AddressFamily == AddressFamily.InterNetwork
            ? string.Equals(address.ToString(), text, StringComparison.Ordinal)
            : text!.Contains(':', StringComparison.Ordinal))
            ? address
            : null;
}
