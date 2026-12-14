namespace SaasBtp.Identity.Clients;

/// <summary>Whether the web client has been written to the store since the host started.</summary>
internal sealed class WebClientState
{
    private volatile bool _registered;

    /// <summary>True once the client is in the store.</summary>
    public bool IsRegistered => _registered;

    /// <summary>Records that the client is in the store.</summary>
    public void MarkRegistered() => _registered = true;
}
