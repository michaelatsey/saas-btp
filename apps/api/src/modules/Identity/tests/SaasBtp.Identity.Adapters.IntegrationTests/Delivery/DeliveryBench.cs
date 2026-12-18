using System.Collections.Concurrent;
using MicroKit.Result;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// The Identity module as <c>AddIdentityModule</c> registers it, in the environment a test names,
/// with every delivery setting valid and both providers' base addresses on a <see cref="ProviderStub"/>,
/// and the log entries it writes recorded.
/// </summary>
internal sealed class DeliveryBench : IAsyncDisposable
{
    public const string AccountSid = "ACaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public const string ApiKeySid = "SKbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    public const string ApiKeySecret = "twilio-key-secret-7Hq2";
    public const string SenderId = "SaaS BTP";
    public const string ResendKey = "re_resend-key-secret-9Lm4";
    public const string From = "SaaS BTP <codes@notify.saasbtp.ci>";
    public const string Origin = "https://id.saasbtp.ci";
    public const string StopSecret = "StopSecret0123456789";
    public const string CodeDigits = "48151623";

    /// <summary>A fake Twilio Auth Token, which verifies the callbacks (#265).</summary>
    public const string AuthToken = "fake-twilio-auth-token-4Kp9";

    /// <summary>
    /// A fake Resend webhook signing secret, <c>whsec_</c> then a base64 key (#265), built at run time so that no
    /// such value is written in a source file.
    /// </summary>
    public static string WebhookSecret => "whsec_" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("fake-resend-webhook-key-2Vn6!!"));

    public static readonly Contact Phone = Reader.Read("+2250747318432").Value;
    public static readonly Contact France = Reader.Read("+33612345678").Value;
    public static readonly Contact Address = Reader.Read("Awa.Kone@exemple.ci").Value;

    public static readonly MessageSettings Messages = MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", Origin).Value;

    private readonly ServiceProvider _provider;

    private DeliveryBench(ProviderStub stub, ServiceProvider provider, RecordingLoggerProvider logs)
    {
        Stub = stub;
        _provider = provider;
        Logs = logs;
    }

    private static ContactReader Reader => new(DestinationList.Create(["+225", "+33"]).Value, e => e?.ToUpperInvariant());

    public ProviderStub Stub { get; }

    public RecordingLoggerProvider Logs { get; }

    public IServiceProvider Services => _provider;

    public static SignInCode Code => SignInCode.TryParse(CodeDigits, out var code) ? code : throw new InvalidOperationException();

    public static StopLink Link => StopLink.Create($"{Origin}/stop#{StopSecret}", Messages).Value;

    public static MessageRenderer Renderer => new(Messages);

    /// <summary>A code message, a stop code and a notice with the stop link.</summary>
    public static readonly string[] KindNames = ["code", "stop code", "notice with the stop link"];

    public static Message MessageOf(string kind) => kind switch
    {
        "code" => Message.Code(Code),
        "stop code" => Message.StopCode(Code),
        "notice with the stop link" => Message.RecoveryRequestedWithStopLink(
            new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero),
            Removals.Of([Phone], factorRemoved: false),
            null,
            Link),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>Every delivery setting, valid, the base addresses on <paramref name="stub"/>.</summary>
    public static Dictionary<string, string?> Settings(Uri? stub) => new()
    {
        ["Contacts:Destinations:0"] = "+225",
        ["Messages:PlatformName"] = Messages.PlatformName,
        ["Messages:OperatorPhone"] = Messages.OperatorPhone,
        ["Messages:OperatorEmail"] = Messages.OperatorEmail,
        ["Messages:IdentityOrigin"] = Messages.IdentityOrigin,
        ["Delivery:Twilio:AccountSid"] = AccountSid,
        ["Delivery:Twilio:ApiKeySid"] = ApiKeySid,
        ["Delivery:Twilio:ApiKeySecret"] = ApiKeySecret,
        ["Delivery:Twilio:SenderId"] = SenderId,
        ["Delivery:Twilio:BaseAddress"] = stub?.ToString(),
        ["Delivery:Resend:ApiKey"] = ResendKey,
        ["Delivery:Resend:From"] = From,
        ["Delivery:Resend:BaseAddress"] = stub?.ToString(),
    };

    /// <summary>The settings' groups, each with its keys.</summary>
    public static readonly Dictionary<string, string[]> Groups = new()
    {
        ["Messages"] = ["Messages:PlatformName", "Messages:OperatorPhone", "Messages:OperatorEmail", "Messages:IdentityOrigin"],
        ["Delivery:Twilio"] = ["Delivery:Twilio:AccountSid", "Delivery:Twilio:ApiKeySid", "Delivery:Twilio:ApiKeySecret", "Delivery:Twilio:SenderId"],
        ["Delivery:Resend"] = ["Delivery:Resend:ApiKey", "Delivery:Resend:From"],
        ["Contacts:Destinations"] = ["Contacts:Destinations:0"],
    };

    /// <summary>
    /// Starts a stub and the module in <paramref name="environment"/> (Development by default), with
    /// <see cref="Settings"/> edited by <paramref name="edit"/> and the services by <paramref name="configure"/>.
    /// </summary>
    public static async Task<DeliveryBench> StartAsync(
        string environment = "Development",
        Action<Dictionary<string, string?>>? edit = null,
        Action<IServiceCollection>? configure = null)
    {
        var stub = await ProviderStub.StartAsync(TestContext.Current.CancellationToken);
        var settings = Settings(stub.Address);
        edit?.Invoke(settings);

        var logs = new RecordingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddIdentityModule(Configuration(settings), environment);
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        return new DeliveryBench(stub, provider, logs);
    }

    public static IConfiguration Configuration(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Where(s => s.Value is not null)).Build();

    /// <summary>Sends <paramref name="message"/> to <paramref name="to"/> through the port, resolved now.</summary>
    public Task<Result<SentMessage>> SendAsync(Contact to, Message message, CancellationToken? cancellationToken = null) =>
        _provider.GetRequiredService<IMessageDelivery>().SendAsync(to, message, cancellationToken ?? TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await Stub.DisposeAsync();
    }
}

/// <summary>Records every log entry, with its rendered message, its state's values, its scopes and its exception.</summary>
internal sealed class RecordingLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Recorder(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    private sealed class Recorder(RecordingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => owner._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.Select(p => $"{p.Key}={p.Value}").ToList()
                : [];
            var scopes = new List<string>();
            owner._scopes.ForEachScope((scope, list) => list.Add(scope?.ToString() ?? ""), scopes);
            owner._entries.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), values, scopes, exception?.ToString()));
        }
    }
}

/// <summary>One recorded log entry.</summary>
internal sealed record LogEntry(string Category, LogLevel Level, string Message, IReadOnlyList<string> Values, IReadOnlyList<string> Scopes, string? Exception)
{
    /// <summary>Everything the entry holds, as one text.</summary>
    public string AllText => string.Join(" | ", [Category, Message, .. Values, .. Scopes, Exception ?? ""]);
}
