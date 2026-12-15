namespace SaasBtp.Identity.Adapters.OperatorConsole;

/// <summary>
/// The sign-in challenges already used, kept in the host's memory (ADR-ARCH-074 decision 2): a passkey ceremony's
/// state lives in its cookie, which a copy outlives within its 5 minutes, and Identity's handler checks the
/// signature counter only when the authenticator keeps one. A challenge is recorded once its assertion has been
/// verified, so that the same ceremony never signs in twice, whatever the authenticator.
/// </summary>
/// <remarks>
/// Only a verified operator passkey records a challenge, so that no anonymous request adds anything here. Each
/// is kept for the ceremony's lifetime from its use, which covers what remains of its cookie's; a restart forgets
/// them, as it forgets the Data Protection keys without which no earlier ceremony cookie is read.
/// </remarks>
internal sealed class ConsoleChallenges(TimeProvider clock)
{
    private readonly Dictionary<string, DateTimeOffset> _used = new(StringComparer.Ordinal);

    private readonly Lock _gate = new();

    /// <summary>Records the challenge as used: false when it was used already, within the ceremony's lifetime.</summary>
    public bool TryUse(string challenge)
    {
        ArgumentException.ThrowIfNullOrEmpty(challenge);
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            foreach (var (used, until) in _used.ToList())
            {
                if (until <= now)
                    _used.Remove(used);
            }

            return _used.TryAdd(challenge, now + ConsoleRegistration.Ceremony);
        }
    }
}
