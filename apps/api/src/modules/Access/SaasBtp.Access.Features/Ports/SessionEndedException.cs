namespace SaasBtp.Access.Features.Ports;

/// <summary>
/// The caller's session ended before a unit of work of a port began: no statement of the module ran in it, and
/// nothing was written (ADR-ARCH-054 decision 4). Every port that runs one may throw it, and every endpoint
/// answers it 401 with a bare <c>Bearer</c> challenge, as the host answers a token whose session has ended.
/// </summary>
internal sealed class SessionEndedException : Exception
{
    private const string DefaultMessage = "The session of the caller has ended.";

    public SessionEndedException()
        : base(DefaultMessage)
    {
    }

    public SessionEndedException(string message)
        : base(message)
    {
    }

    public SessionEndedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
