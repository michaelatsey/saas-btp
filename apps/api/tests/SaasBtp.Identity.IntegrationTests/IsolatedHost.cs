using System.Diagnostics;
using System.Text.Json;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The identity host run as its own process with no configuration: an empty environment but for
/// the host environment's name and the variables a test names, an empty working directory, and no
/// argument but the address it listens on. Nothing of the machine or of the test run reaches it, so
/// a test that passes here proves the host needs no setting (#258, Done when).
/// </summary>
internal sealed class IsolatedHost : IDisposable
{
    private const string ListeningPrefix = "Now listening on: ";

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    private readonly Process process;
    private readonly string workingDirectory;

    private IsolatedHost(Process process, string workingDirectory)
    {
        this.process = process;
        this.workingDirectory = workingDirectory;
    }

    /// <summary>The address the host listens on, once <see cref="StartAsync"/> has returned.</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>
    /// Starts the host in <paramref name="environment"/> and returns once it logs the address it
    /// listens on.
    /// </summary>
    public static async Task<IsolatedHost> StartAsync(
        string environment, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? variables = null)
    {
        var workingDirectory = Directory.CreateTempSubdirectory("saasbtp-identity-").FullName;
        var startInfo = new ProcessStartInfo(Dotnet())
        {
            RedirectStandardOutput = true,
            WorkingDirectory = workingDirectory,
        };
        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "SaasBtp.Identity.dll"));
        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add("http://127.0.0.1:0");

        startInfo.Environment.Clear();
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = environment;
        foreach (var (name, value) in variables ?? new Dictionary<string, string>())
        {
            startInfo.Environment[name] = value;
        }

        var host = new IsolatedHost(
            Process.Start(startInfo) ?? throw new InvalidOperationException("The identity host process did not start."),
            workingDirectory);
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
    /// Reads log lines up to the first entry <paramref name="isExpected"/> accepts. Every line read
    /// on the way must be one complete JSON object: that is what "single-line JSON" means.
    /// </summary>
    public async Task<JsonElement> ReadUntilAsync(Func<JsonElement, bool> isExpected, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken)
                ?? throw new InvalidOperationException("The identity host process ended before the expected log entry.");

            var entry = ParseSingleLineJson(line);
            if (isExpected(entry))
            {
                return entry;
            }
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
