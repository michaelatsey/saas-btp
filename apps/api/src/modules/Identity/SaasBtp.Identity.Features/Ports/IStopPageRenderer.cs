namespace SaasBtp.Identity.Features.Ports;

/// <summary>The stop page, rendered as static HTML (contract.md §3.3; ADR-ARCH-071, ADR-ARCH-080).</summary>
internal interface IStopPageRenderer
{
    /// <summary>The page, as one HTML document: the same for every link, since no request carries a link's secret here.</summary>
    Task<string> RenderAsync();
}
