using System.Reflection;
using System.Text.Json;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// Reads <c>apps/api/openapi/identity-v1.json</c> as it stands in the working tree: the file the
/// identity host's build writes and the repository commits (ADR-ARCH-057 decision 9).
/// </summary>
public sealed class OpenApiDocumentTests
{
    [Fact]
    public void TheDocumentIsTheIdentityHostsV1()
    {
        using var document = ReadDocument();

        var root = document.RootElement;
        Assert.StartsWith("3.", root.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        Assert.Equal("SaasBtp.Identity | v1", root.GetProperty("info").GetProperty("title").GetString());
    }

    /// <summary>The <c>/api/v1</c> group is mapped and the module has no slice yet (#258).</summary>
    [Fact]
    public void TheDocumentDescribesNoPathYet()
    {
        using var document = ReadDocument();

        var paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(path => path.Name);

        Assert.Empty(paths);
    }

    private static JsonDocument ReadDocument()
    {
        var path = typeof(OpenApiDocumentTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "OpenApiDocumentPath")
            .Value!;

        return JsonDocument.Parse(File.ReadAllText(path));
    }
}
