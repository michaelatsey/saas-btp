namespace SaasBtp.Identity.Server;

/// <summary>
/// The audience of the access tokens a refresh with <c>scope=sync</c> is answered with (ADR-ARCH-059
/// decision 9): the one the PowerSync service requires, from the setting <c>Identity:SyncAudience</c>. It is
/// not a secret. Unset or blank, there is none, and such a refresh is refused.
/// </summary>
/// <param name="Value">The audience, or null when none is configured.</param>
internal sealed record SyncAudience(string? Value)
{
    public const string Setting = "Identity:SyncAudience";

    /// <summary>Reads and checks the setting.</summary>
    /// <remarks>
    /// The audiences of the two hosts are refused whatever the case and the trailing slashes:
    /// Microsoft.IdentityModel ignores a trailing slash when it compares audiences, by default
    /// (<c>TokenValidationParameters.IgnoreTrailingSlashWhenValidatingAudience</c>), so the API host would
    /// accept a token for <c>saasbtp-api/</c>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The setting is refused; the message names it.</exception>
    public static SyncAudience Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var value = configuration[Setting];
        if (string.IsNullOrWhiteSpace(value))
            return new SyncAudience(Value: null);

        var compared = value.TrimEnd('/');
        if (value.Any(char.IsWhiteSpace)
            || string.Equals(compared, IdentityAudiences.Api, StringComparison.OrdinalIgnoreCase)
            || string.Equals(compared, IdentityAudiences.Identity, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{Setting} must be one audience without white space, and neither {IdentityAudiences.Api} nor {IdentityAudiences.Identity}.");
        }

        return new SyncAudience(value);
    }
}
