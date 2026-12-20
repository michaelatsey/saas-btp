using SaasBtp.Identity.Features.Recoveries.Assisted;

namespace SaasBtp.Identity.Features.Ports;

/// <summary>The page of an assisted recovery's requester, rendered as static HTML (contract.md §3.4; ADR-ARCH-071; #286).</summary>
internal interface IAssistedPageRenderer
{
    /// <summary>The page, as one HTML document.</summary>
    /// <param name="answer">What a post came to, or null when the page is opened.</param>
    /// <param name="contact">The contact as the post wrote it, written again in its field when a code must be entered again.</param>
    Task<string> RenderAsync(ConfirmAssistedRequestOutcome? answer, string? contact);
}
