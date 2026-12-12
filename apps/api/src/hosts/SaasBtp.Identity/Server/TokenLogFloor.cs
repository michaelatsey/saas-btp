namespace SaasBtp.Identity.Server;

/// <summary>
/// Keeps OpenIddict's log categories at <see cref="LogLevel.Debug"/> or above, whatever the configuration
/// says: no token and no code reaches a log (contract.md §6).
/// </summary>
/// <remarks>
/// <para>
/// OpenIddict 7.9.0 writes the raw tokens it validates and generates at <c>Trace</c> only
/// (<c>OpenIddictServerHandlers.Protection.cs</c>), and redacts the codes and tokens of the requests and
/// responses it logs at higher levels (<c>OpenIddictMessage.ToString</c>). So an operator who turns
/// diagnostic logging on must not reach <c>Trace</c> there.
/// </para>
/// <para>
/// A filter added for the category is not enough: .NET applies one rule to each provider and category, the
/// most specific (Microsoft Learn, "Logging in C# and .NET", How filtering rules are applied), so a
/// configured rule that names a provider or a longer category would win over it. Every rule, however
/// configured, therefore carries the floor, and one more, the least specific, carries it where none
/// matches. It runs after the configuration is read, at each reload too.
/// </para>
/// </remarks>
internal static class TokenLogFloor
{
    private const string Category = "OpenIddict";

    public static void AddTokenLogFloor(this IServiceCollection services) =>
        services.PostConfigure<LoggerFilterOptions>(static options =>
        {
            var configured = options.Rules.ToList();
            options.Rules.Clear();

            // First, since the last of two equally specific rules applies: a configured one for every
            // provider and category takes its place. The minimum level is what applies without any rule.
            options.Rules.Add(WithFloor(new LoggerFilterRule(null, null, options.MinLevel, null)));
            foreach (var rule in configured)
            {
                options.Rules.Add(WithFloor(rule));
            }
        });

    private static LoggerFilterRule WithFloor(LoggerFilterRule rule) =>
        new(rule.ProviderName, rule.CategoryName, rule.LogLevel, (provider, category, level) =>
            (level >= LogLevel.Debug || category?.StartsWith(Category, StringComparison.OrdinalIgnoreCase) is not true)
            && (rule.Filter?.Invoke(provider, category, level) ?? true));
}
