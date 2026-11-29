namespace SaasBtp.Identity.Clients;

/// <summary>The field client's settings, section <c>Identity:FieldClient</c>.</summary>
internal sealed class FieldClientOptions
{
    /// <summary>The field client's one redirect URI.</summary>
    public string? RedirectUri { get; set; }
}
