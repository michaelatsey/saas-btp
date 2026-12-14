using System.Net;
using MicroKit.Result;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The ports of a sign-in code request as fakes, sharing one journal of the calls, in order, each with
/// the cancellation token it was given, so that a test reads what ran, in which order, on which token.
/// </summary>
internal sealed class SignInCodeBench
{
    public static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    public const string Phone = "+2250747318432";

    public const string Token = "token-1";

    public static readonly IPAddress Client = IPAddress.Parse("203.0.113.7");

    public SignInCodeBench()
    {
        Turnstile = new FakeTurnstile(Journal);
        Store = new FakeSignInCodeStore(Journal);
        Addresses = new FakeAddressLimit(Journal);
        Delivery = new JournalDelivery(Journal);
        Handler = new RequestSignInCodeHandler(
            new ContactReader(DestinationList.Create(["+225"]).Value, email => email.ToUpperInvariant()),
            Turnstile, Store, Addresses, Delivery, Clock, Logs.CreateLogger<RequestSignInCodeHandler>());
    }

    public List<(string Call, CancellationToken Token)> Journal { get; } = [];

    public FakeTimeProvider Clock { get; } = new(Now);

    public CapturingLogs Logs { get; } = new();

    public FakeTurnstile Turnstile { get; }

    public FakeSignInCodeStore Store { get; }

    public FakeAddressLimit Addresses { get; }

    public JournalDelivery Delivery { get; }

    public RequestSignInCodeHandler Handler { get; }

    public IEnumerable<string> Calls => Journal.Select(entry => entry.Call);
}

internal sealed class FakeTurnstile(List<(string, CancellationToken)> journal) : ITurnstileVerifier
{
    public TurnstileVerdict Verdict { get; set; } = TurnstileVerdict.Passed;

    public Exception? Throws { get; set; }

    /// <summary>Runs as the check starts: a test cancels the client's token there.</summary>
    public Action? Starting { get; set; }

    public Task<TurnstileVerdict> VerifyAsync(string? token, string action, IPAddress? remoteIp, CancellationToken cancellationToken = default)
    {
        journal.Add(("verify", cancellationToken));
        Starting?.Invoke();
        if (Throws is { } failure)
            throw failure;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(token is null ? TurnstileVerdict.Refused : Verdict);
    }
}

internal sealed class FakeSignInCodeStore(List<(string, CancellationToken)> journal) : ISignInCodeStore
{
    public static readonly SignInCode Code = SignInCode.TryParse("12345678", out var code) ? code : throw new InvalidOperationException();

    public TokenAcceptance Acceptance { get; set; } = TokenAcceptance.Accepted;

    public CodeRecording Recording { get; set; } = new CodeRecording.Recorded(Code, "hash-1", SignInCodeBench.Now);

    public DateTimeOffset? Refusal { get; set; }

    /// <summary>The member that throws <see cref="Failure"/>: accept, record, refusal or withdraw.</summary>
    public string? ThrowsFrom { get; set; }

    public Exception Failure { get; set; } = new InvalidOperationException("store failed");

    public List<string> Withdrawn { get; } = [];

    /// <summary>Runs as each member starts, before it throws or answers: a test cancels a token there.</summary>
    public Action<string>? Starting { get; set; }

    public Task<TokenAcceptance> AcceptTokenAsync(string token, CancellationToken cancellationToken = default) =>
        Run("accept", () => Acceptance, cancellationToken);

    public Task<CodeRecording> RecordAsync(Contact contact, CancellationToken cancellationToken = default) =>
        Run("record", () => Recording, cancellationToken);

    public Task<DateTimeOffset?> RefusalAsync(Contact contact, CancellationToken cancellationToken = default) =>
        Run("refusal", () => Refusal, cancellationToken);

    public Task WithdrawAsync(Contact contact, string codeHash, CancellationToken cancellationToken = default) =>
        Run("withdraw", () =>
        {
            Withdrawn.Add(codeHash);
            return true;
        }, cancellationToken);

    private Task<T> Run<T>(string call, Func<T> result, CancellationToken cancellationToken)
    {
        journal.Add((call, cancellationToken));
        Starting?.Invoke(call);
        if (ThrowsFrom == call)
            throw Failure;
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(result());
    }
}

internal sealed class FakeAddressLimit(List<(string, CancellationToken)> journal) : IClientAddressLimit
{
    public AddressPermit Permit { get; set; } = AddressPermit.Granted.Instance;

    public AddressPermit TryAcquire(IPAddress? client)
    {
        journal.Add(("permit", CancellationToken.None));
        return Permit;
    }
}

internal sealed class JournalDelivery(List<(string, CancellationToken)> journal) : IMessageDelivery
{
    public List<(Contact To, Message Message)> Sent { get; } = [];

    public Error? Failure { get; set; }

    public Exception? Throws { get; set; }

    public Task<Result<SentMessage>> SendAsync(Contact to, Message message, CancellationToken cancellationToken)
    {
        journal.Add(("send", cancellationToken));
        if (Throws is { } failure)
            throw failure;
        Sent.Add((to, message));
        Result<SentMessage> result = Failure is { } error ? error : new SentMessage("fake-1");
        return Task.FromResult(result);
    }
}

/// <summary>The host's lifetime, with a stop a test can trigger.</summary>
internal sealed class FakeLifetime : IHostApplicationLifetime, IDisposable
{
    private readonly CancellationTokenSource _stopped = new();

    public CancellationToken ApplicationStarted => CancellationToken.None;

    public CancellationToken ApplicationStopping => _stopped.Token;

    public CancellationToken ApplicationStopped => _stopped.Token;

    public void StopApplication() => _stopped.Cancel();

    public void Dispose() => _stopped.Dispose();
}

/// <summary>Every log line written, with its level and its formatted message.</summary>
internal sealed class CapturingLogs : ILoggerFactory, ILoggerProvider
{
    private readonly List<(LogLevel Level, string Message)> _lines = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Lines
    {
        get
        {
            lock (_lines)
                return [.. _lines];
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public ILogger<T> CreateLogger<T>() => new Logger<T>(this);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    private sealed class Logger(CapturingLogs logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (logs._lines)
                logs._lines.Add((logLevel, formatter(state, exception)));
        }
    }
}
