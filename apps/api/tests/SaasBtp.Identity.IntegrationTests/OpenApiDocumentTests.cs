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

    /// <summary>
    /// <c>GET /api/v1/operator</c> (contract.md §3.1, #393): anonymous, with no body, answering 200 with
    /// the operator's <c>phone</c> and <c>email</c>, both required strings, or 500 with no body
    /// (ADR-ARCH-040 decision 1). This asserts the operation, not that it is the only one.
    /// </summary>
    [Fact]
    public void TheDocumentDescribesTheOperatorOperation()
    {
        using var document = ReadDocument();

        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/operator", out var operatorPath), "No /api/v1/operator path in identity-v1.json.");
        Assert.Equal(["get"], operatorPath.EnumerateObject().Select(operation => operation.Name));

        var get = operatorPath.GetProperty("get");
        Assert.Equal("ReadOperator", get.GetProperty("operationId").GetString());
        Assert.False(get.TryGetProperty("requestBody", out _), "GET /api/v1/operator describes a request body.");
        Assert.False(get.TryGetProperty("parameters", out _), "GET /api/v1/operator describes a parameter.");
        Assert.False(get.TryGetProperty("security", out _), "GET /api/v1/operator describes a security requirement.");
        Assert.False(document.RootElement.TryGetProperty("security", out _), "The document describes a global security requirement.");

        var responses = get.GetProperty("responses");
        Assert.Equal(["200", "500"], responses.EnumerateObject().Select(response => response.Name));
        var ok = responses.GetProperty("200").GetProperty("content");
        Assert.Equal(["application/json"], ok.EnumerateObject().Select(content => content.Name));
        Assert.Equal(
            "#/components/schemas/OperatorResponse",
            ok.GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());
        Assert.False(responses.GetProperty("500").TryGetProperty("content", out _), "The 500 of GET /api/v1/operator describes a body.");

        var schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("OperatorResponse");
        string[] properties = ["phone", "email"];
        Assert.Equal(properties, schema.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(properties, schema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        foreach (var property in properties)
        {
            Assert.Equal("string", schema.GetProperty("properties").GetProperty(property).GetProperty("type").GetString());
        }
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
