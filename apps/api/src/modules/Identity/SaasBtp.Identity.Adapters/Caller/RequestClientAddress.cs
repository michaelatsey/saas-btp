using System.Net;
using Microsoft.AspNetCore.Http;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.Caller;

/// <summary>
/// The client address port, from the current HTTP request's connection, as the host's Forwarded Headers
/// Middleware set it (ADR-ARCH-055 decision 7): the address the per-IP limit on code requests reads too.
/// </summary>
internal sealed class RequestClientAddress(IHttpContextAccessor requests) : IClientAddress
{
    public IPAddress? Current => requests.HttpContext?.Connection.RemoteIpAddress;
}
