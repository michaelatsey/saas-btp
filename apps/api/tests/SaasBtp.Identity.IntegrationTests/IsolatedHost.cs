namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The identity host run as its own process with no configuration: an empty environment but for
/// the host environment's name and the variables a test names, an empty working directory, and no
/// argument but the address it listens on. Nothing of the machine or of the test run reaches it, so
/// a test that passes here proves the host needs no setting but those it was given (#258, #271).
/// </summary>
/// <remarks>
/// Standard output and standard error are read from the start, line by line, whether a test reads
/// them or not, so that a host that logs much never blocks on a full pipe.
/// </remarks>
internal sealed class IsolatedHost : IDisposable
{
    private const string ListeningPrefix = "Now listening on: ";

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    private readonly Process process;
    private readonly string workingDirectory;
    private readonly Channel<string> output = Channel.CreateUnbounded<string>();
    private readonly ConcurrentQueue<string> errors = new();
    private readonly List<JsonElement> entries = [];

    private IsolatedHost(Process process, string workingDirectory)
    {
        this.process = process;
        this.workingDirectory = workingDirectory;
    }

    /// <summary>The address the host listens on, once <see cref="StartAsync"/> has returned.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>Every log entry <see cref="ReadUntilAsync"/> has read so far, in order.</summary>
    public IReadOnlyList<JsonElement> Entries => entries;

    /// <summary>
    /// Starts the host in <paramref name="environment"/> and returns once it logs the address it
    /// listens on.
    /// </summary>
    public static async Task<IsolatedHost> StartAsync(
        string environment, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? variables = null)
    {
        var host = Launch(environment, variables);
        try
        {
            var listening = await host.ReadUntilAsync(entry => ListeningAddress(entry) is not null, cancellationToken);
            host.Address = ListeningAddress(listening)!;
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts the host in <paramref name="environment"/> and waits for its process to end, sending it
    /// no request: what a host that refuses to start does. The host is stopped if it is still running
    /// when <paramref name="cancellationToken"/> is cancelled. <paramref name="command"/>, when given, is the
    /// whole command line, as the maintainer types a command of the host's binary; the address is then set
    /// through the environment.
    /// </summary>
    public static async Task<HostExit> RunToExitAsync(
        string environment, IReadOnlyDictionary<string, string> variables, CancellationToken cancellationToken,
        IReadOnlyList<string>? command = null)
    {
        using var host = Launch(environment, variables, command);
        var lines = new List<string>();
        await foreach (var line in host.output.Reader.ReadAllAsync(cancellationToken))
        {
            lines.Add(line);
        }

        await host.process.WaitForExitAsync(cancellationToken);

        return new HostExit(host.process.ExitCode, lines, [.. host.errors]);
    }

    /// <summary>
    /// Reads log lines up to the first entry <paramref name="isExpected"/> accepts. Every line read
    /// on the way must be one complete JSON object: that is what "single-line JSON" means.
    /// </summary>
    public async Task<JsonElement> ReadUntilAsync(Func<JsonElement, bool> isExpected, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (!await output.Reader.WaitToReadAsync(cancellationToken))
            {
                throw new InvalidOperationException(
                    $"The identity host process ended before the expected log entry. Standard error: {string.Join(Environment.NewLine, errors)}");
            }

            while (output.Reader.TryRead(out var line))
            {
                var entry = ParseSingleLineJson(line);
                entries.Add(entry);
                if (isExpected(entry))
                {
                    return entry;
                }
            }
        }
    }

    /// <summary>
    /// Reads log lines until the host has logged each of <paramref name="messages"/>, in any order,
    /// counting the entries already read: the two clients' registrations run side by side.
    /// </summary>
    public async Task ReadUntilEachAsync(CancellationToken cancellationToken, params string[] messages)
    {
        bool Logged(string message) => entries.Any(entry => HasMessage(entry, message));

        while (messages.FirstOrDefault(message => !Logged(message)) is not null)
        {
            await ReadUntilAsync(entry => messages.Any(message => HasMessage(entry, message)), cancellationToken);
        }
    }

    /// <summary>The value named <paramref name="name"/> in one of a log entry's scopes, if any.</summary>
    public static string? ScopeValue(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty("Scopes", out var scopes))
        {
            return null;
        }

        foreach (var scope in scopes.EnumerateArray())
        {
            if (scope.ValueKind == JsonValueKind.Object && scope.TryGetProperty(name, out var value))
            {
                return value.ToString();
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="entry"/>'s message is exactly <paramref name="message"/>.</summary>
    public static bool HasMessage(JsonElement entry, string message) =>
        entry.TryGetProperty("Message", out var value) && value.GetString() == message;

    public void Dispose()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The process had already exited.
        }

        process.WaitForExit(StopTimeout);
        process.Dispose();
        Directory.Delete(workingDirectory, recursive: true);
    }

    private static IsolatedHost Launch(
        string environment, IReadOnlyDictionary<string, string>? variables, IReadOnlyList<string>? command = null)
    {
        var workingDirectory = Directory.CreateTempSubdirectory("saasbtp-identity-").FullName;
        var startInfo = new ProcessStartInfo(Dotnet())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory,
        };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "SaasBtp.Identity.dll"));
        foreach (var argument in command ?? [])
        {
            startInfo.ArgumentList.Add(argument);
        }

        // A command is passed alone, as the maintainer types it: the address then comes from the environment.
        if (command is null)
        {
            startInfo.ArgumentList.Add("--urls");
            startInfo.ArgumentList.Add("http://127.0.0.1:0");
        }

        startInfo.Environment.Clear();
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = environment;
        if (command is not null)
        {
            startInfo.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        }

        foreach (var (name, value) in variables ?? new Dictionary<string, string>())
        {
            startInfo.Environment[name] = value;
        }

        var process = new Process { StartInfo = startInfo };
        var host = new IsolatedHost(process, workingDirectory);
        process.OutputDataReceived += (_, line) =>
        {
            if (line.Data is null)
            {
                host.output.Writer.TryComplete();
            }
            else
            {
                host.output.Writer.TryWrite(line.Data);
            }
        };
        process.ErrorDataReceived += (_, line) =>
        {
            if (line.Data is not null)
            {
                host.errors.Enqueue(line.Data);
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException("The identity host process did not start.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return host;
    }

    /// <summary>
    /// The full path of the <c>dotnet</c> executable on the test run's <c>PATH</c>: the host's
    /// environment is empty, so it is not looked up there.
    /// </summary>
    private static string Dotnet()
    {
        var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException($"No {name} on PATH.");
    }

    private static JsonElement ParseSingleLineJson(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);

            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            Assert.Fail($"A log line is not a single-line JSON object: {line}");
            throw;
        }
    }

    private static Uri? ListeningAddress(JsonElement entry)
    {
        var message = entry.GetProperty("Message").GetString();

        return message is not null && message.StartsWith(ListeningPrefix, StringComparison.Ordinal)
            ? new Uri(message[ListeningPrefix.Length..])
            : null;
    }
}

/// <summary>How a host run by <see cref="IsolatedHost.RunToExitAsync"/> ended.</summary>
/// <param name="ExitCode">The process's exit code.</param>
/// <param name="Output">Every line it wrote to standard output.</param>
/// <param name="Errors">Every line it wrote to standard error.</param>
internal sealed record HostExit(int ExitCode, IReadOnlyList<string> Output, IReadOnlyList<string> Errors)
{
    /// <summary>Whether the host logged the address it listens on, i.e. whether it started.</summary>
    public bool Listened => Output.Any(line => line.Contains("Now listening on: ", StringComparison.Ordinal));

    /// <summary>Everything the process wrote, standard output then standard error.</summary>
    public string AllText => string.Join(Environment.NewLine, Output.Concat(Errors));
}
