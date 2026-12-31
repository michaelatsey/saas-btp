using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace SaasBtp.Site.Adapters.IntegrationTests;

/// <summary>
/// The Site module as <c>AddSiteModule</c> registers it, connected as <c>saasbtp_api</c> to the
/// migrated database, with what a host provides around it: the subject port, the session port and its
/// re-check, which accepts every session (<see cref="TestSession"/>), a clock fixed at <see cref="Now"/>, and a log that records the commands EF Core executes.
/// </summary>
internal sealed class ModuleServices : IAsyncDisposable
{
    /// <summary>The instant the creations of these tests read from their clock.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 22, 8, 15, 30, 250, TimeSpan.Zero);

    private readonly ServiceProvider _provider;

    private ModuleServices(ServiceProvider provider, TestSubject subject, CommandLog commands)
    {
        _provider = provider;
        Subject = subject;
        Commands = commands;
    }

    /// <summary>The subject the host would read from the validated token.</summary>
    public TestSubject Subject { get; }

    /// <summary>The commands EF Core executed, in order.</summary>
    public CommandLog Commands { get; }

    /// <summary>
    /// Registers the module on <paramref name="connectionString"/>, with the re-check
    /// <paramref name="recheck"/>, or none when it is null.
    /// </summary>
    public static ModuleServices Start(string connectionString, string? recheck = TestSession.Active)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var subject = new TestSubject();
        var commands = new CommandLog();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(commands));
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddSingleton<IUnitOfWorkSubject>(subject);
        services.AddSession(recheck);
        services.AddSiteModule(Configuration(connectionString));

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        return new ModuleServices(provider, subject, commands);
    }

    /// <summary>A configuration holding only the connection string the module reads.</summary>
    public static IConfiguration Configuration(string? connectionString) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:SaasBtp"] = connectionString })
            .Build();

    public AsyncServiceScope Scope() => _provider.CreateAsyncScope();

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

/// <summary>The subject port, set by the test as the host sets it from the token.</summary>
internal sealed class TestSubject : IUnitOfWorkSubject
{
    public Guid? Current { get; set; }
}

/// <summary>
/// The session port and the re-check a host registers before the module (ADR-ARCH-054 decision 4). The
/// statements stand in for <c>identity.session_is_active</c>, which the API host's tests run on real sessions.
/// </summary>
internal sealed class TestSession : IUnitOfWorkSession
{
    /// <summary>A re-check that finds every session active.</summary>
    public const string Active = "select @session is not null";

    /// <summary>A re-check that finds every session ended.</summary>
    public const string Ended = "select @session is null";

    public Guid? Current { get; } = Guid.NewGuid();
}

internal static class TestSessionExtensions
{
    /// <summary>Registers the session port, and the re-check <paramref name="checkSql"/> unless it is null.</summary>
    public static void AddSession(this IServiceCollection services, string? checkSql)
    {
        services.AddSingleton<IUnitOfWorkSession, TestSession>();
        if (checkSql is not null)
        {
            services.AddSingleton(new SessionRecheckOptions { CheckSql = checkSql });
        }
    }
}

/// <summary>Records the text of every command EF Core reports as executed.</summary>
internal sealed class CommandLog : ILoggerProvider
{
    private const string Category = "Microsoft.EntityFrameworkCore.Database.Command";

    private readonly Lock _gate = new();

    private readonly List<string> _executed = [];

    /// <summary>The texts of the commands executed so far, in order.</summary>
    public IReadOnlyList<string> Executed
    {
        get
        {
            lock (_gate)
            {
                return [.. _executed];
            }
        }
    }

    public ILogger CreateLogger(string categoryName) =>
        categoryName == Category ? new Logger(this) : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public void Dispose()
    {
    }

    private void Record(string commandText)
    {
        lock (_gate)
        {
            _executed.Add(commandText);
        }
    }

    private sealed class Logger(CommandLog log) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id != RelationalEventId.CommandExecuted.Id || state is not IEnumerable<KeyValuePair<string, object?>> values)
            {
                return;
            }

            if (values.FirstOrDefault(value => value.Key == "commandText").Value is string commandText)
            {
                log.Record(commandText);
            }
        }
    }
}
