using System.Net;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>
/// The client address of the current request, as the host's pipeline settled it (ADR-ARCH-055 decision 7, or
/// the decision that replaces it): a slice reads it through this port, which the Adapters implement from the
/// current HTTP request (ADR-ARCH-034 decision 1), as it reads the caller through <see cref="ICaller"/>.
/// </summary>
internal interface IClientAddress
{
    /// <summary>The client's address, or null when the current request has none or there is no request.</summary>
    IPAddress? Current { get; }
}
