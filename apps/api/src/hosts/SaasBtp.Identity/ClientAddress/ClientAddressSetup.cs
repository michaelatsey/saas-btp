using Microsoft.AspNetCore.HttpOverrides;

namespace SaasBtp.Identity.ClientAddress;

/// <summary>
/// The client address and the scheme the identity host's pipeline settles on (ADR-ARCH-084, ADR-ARCH-085,
/// ADR-ARCH-086 decision 3): the Forwarded Headers Middleware, first in the pipeline, reads
/// <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> only from the proxy <c>ClientAddress:KnownProxy</c>
/// names, one hop, so that the per-IP limit and Siteverify's <c>remoteip</c> get the client's address and not
/// the proxy's, and OpenIddict sees the https request the client made and not the proxy's http one.
/// </summary>
/// <remarks>
/// <para>
/// The middleware's options (Microsoft Learn, "Configure ASP.NET Core to work with proxy servers and load
/// balancers", and "Security considerations for the ASP.NET Core Kestrel web server", Deployment
/// topologies, read on 2026-12-05): <c>XForwardedFor</c> and <c>XForwardedProto</c>, <c>ForwardLimit</c> 1 (the rightmost value,
/// the one Cloudflare's edge wrote: the proxy appends none, ADR-ARCH-084 decisions 1 and 3),
/// <c>KnownProxies</c> cleared then holding the proxy's address alone, in its IPv4-mapped IPv6 form too since a dual-mode socket gives an IPv4 peer in that form, and
/// <c>KnownIPNetworks</c> cleared (not the obsolete <c>KnownNetworks</c>, ASPDEPR005). Any other peer is not a
/// known proxy: its headers are ignored, and its own address is the client's. The web application's server
/// states the browser's address in a signed proof instead (<see cref="ClientAddressProof"/>).
/// </para>
/// <para>
/// The middleware reads the header as a list in which a double quote opens a quoted text, so a quote the
/// visitor never closes would hide the edge's value. It is therefore given the text after the last comma of the
/// last line only, cut without reading quotes: nothing the visitor wrote reaches its parser (ADR-ARCH-086
/// decision 3). Everything else, the known proxy's check included, stays the middleware's.
/// </para>
/// <para>
/// With the setting unset the middleware is not added at all, since both lists cleared would trust every
/// peer: no forwarded header is honoured from anyone. Outside Development the host then refuses to start,
/// as it does in every environment with a value that is not one IP address, naming the setting and never
/// its value. The proxy's address must be stable: a proxy that changes address is not a known proxy, and
/// every request through it would count against the proxy's own address.
/// </para>
/// <para>
/// ASP.NET Core's own switch of the middleware clears both lists and trusts every peer: the host refuses
/// to start when it is set to true, whether by <c>ASPNETCORE_FORWARDEDHEADERS_ENABLED</c>,
/// <c>DOTNET_FORWARDEDHEADERS_ENABLED</c> or the configuration key <c>ForwardedHeaders_Enabled</c>, which
/// all three set (Microsoft Learn, Kestrel security considerations, Deployment topologies).
/// </para>
/// <para>
/// OpenIddict's transport check is not turned off outside Development (ADR-ARCH-085): a request from the known proxy
/// without <c>X-Forwarded-Proto</c>, or whose last value is <c>http</c>, and any request from another peer
/// stay http, and its endpoints refuse them.
/// </para>
/// <para>
/// None of this is registered while the host generates its OpenAPI document (<c>Program.cs</c>).
/// </para>
/// </remarks>
internal static class ClientAddressSetup
{
    /// <summary>The configuration key ASP.NET Core's forwarded headers switch reads, whatever its prefix.</summary>
    public const string ForwardedHeadersSwitch = "ForwardedHeaders_Enabled";

    public const string SwitchRule =
        "ForwardedHeaders_Enabled (ASPNETCORE_FORWARDEDHEADERS_ENABLED, DOTNET_FORWARDEDHEADERS_ENABLED) must not be true: it trusts every peer's forwarded headers; set ClientAddress:KnownProxy instead.";

    /// <summary>Registers the client address's settings, checked when the host starts, and the middleware's options.</summary>
    public static IServiceCollection AddClientAddress(this IServiceCollection services, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        services.AddOptions<ClientAddressOptions>()
            .BindConfiguration(ClientAddressOptions.Section)
            .Validate(options => !options.IsUnset || environment.IsDevelopment(), ClientAddressOptions.RequiredRule)
            .Validate(options => options.IsUnset || options.Proxy is not null, ClientAddressOptions.AddressRule)
            .Validate<IConfiguration>(
                (_, configuration) => !string.Equals(configuration[ForwardedHeadersSwitch], "true", StringComparison.OrdinalIgnoreCase),
                SwitchRule)
            .ValidateOnStart();

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<ClientAddressOptions>>((forwarded, client) =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                forwarded.ForwardLimit = 1;
                forwarded.KnownProxies.Clear();
                forwarded.KnownIPNetworks.Clear();
                if (client.Value.Proxy is { } proxy)
                {
                    forwarded.KnownProxies.Add(proxy);
                    forwarded.KnownProxies.Add(proxy.IsIPv4MappedToIPv6 ? proxy.MapToIPv4() : proxy.MapToIPv6());
                }
            });

        return services;
    }

    /// <summary>
    /// Adds the Forwarded Headers Middleware when the proxy is set, given the last <c>X-Forwarded-For</c> value
    /// only; nothing otherwise. Reading the settings here checks them, so that an invalid value refuses the start
    /// before the host listens.
    /// </summary>
    public static IApplicationBuilder UseClientAddress(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.ApplicationServices.GetRequiredService<IOptions<ClientAddressOptions>>().Value.IsUnset)
            return app;

        app.Use((context, next) =>
        {
            KeepLastForwardedFor(context.Request.Headers);
            return next(context);
        });
        return app.UseForwardedHeaders();
    }

    /// <summary>
    /// Replaces <c>X-Forwarded-For</c>, when present, by the text after the last comma of its last line. Empty, it
    /// stays empty: the values before it are the visitor's, and are never read in its place.
    /// </summary>
    private static void KeepLastForwardedFor(IHeaderDictionary headers)
    {
        if (!headers.TryGetValue(ForwardedHeadersDefaults.XForwardedForHeaderName, out var lines) || lines.Count == 0)
            return;

        var last = lines[^1] ?? string.Empty;
        headers[ForwardedHeadersDefaults.XForwardedForHeaderName] = last[(last.LastIndexOf(',') + 1)..].Trim();
    }
}
