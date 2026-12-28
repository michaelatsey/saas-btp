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

    /// <summary>
    /// <c>POST /api/v1/sign-in/codes</c> (contract.md §3.1, #395): anonymous, answering 202 and 400 and 500
    /// with no body, 403 and 429 as problem details, 422 as validation problem details. This asserts the
    /// operation, not that it is the only one.
    /// </summary>
    [Fact]
    public void TheDocumentDescribesTheCodeRequest()
    {
        using var document = ReadDocument();

        var paths = document.RootElement.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/v1/sign-in/codes", out var codes), "No /api/v1/sign-in/codes path in identity-v1.json.");
        Assert.Equal(["post"], codes.EnumerateObject().Select(operation => operation.Name));

        var post = codes.GetProperty("post");
        Assert.Equal("RequestSignInCode", post.GetProperty("operationId").GetString());
        Assert.False(post.TryGetProperty("parameters", out _), "POST /api/v1/sign-in/codes describes a parameter.");
        Assert.False(post.TryGetProperty("security", out _), "POST /api/v1/sign-in/codes describes a security requirement.");

        var responses = post.GetProperty("responses");
        Assert.Equal(["202", "400", "403", "422", "429", "500"], responses.EnumerateObject().Select(response => response.Name).Order(StringComparer.Ordinal));
        foreach (var status in new[] { "202", "400", "500" })
        {
            Assert.False(responses.GetProperty(status).TryGetProperty("content", out _), $"The {status} of POST /api/v1/sign-in/codes describes a body.");
        }

        Assert.Equal("#/components/schemas/ProblemDetails", ProblemSchema(responses, "403"));
        Assert.Equal("#/components/schemas/ProblemDetails", ProblemSchema(responses, "429"));
        Assert.Equal("#/components/schemas/HttpValidationProblemDetails", ProblemSchema(responses, "422"));
    }

    /// <summary>
    /// <c>POST /api/v1/sign-in/stops</c> (contract.md §3.1, #283): anonymous, a contact and its code, both required; 204,
    /// 400 and 500 with no body, 409, 410 and 429 as problem details, 422 as validation problem details.
    /// </summary>
    [Fact]
    public void TheDocumentDescribesTheStopAtSignIn()
    {
        using var document = ReadDocument();

        Assert.True(document.RootElement.GetProperty("paths").TryGetProperty("/api/v1/sign-in/stops", out var stops), "No /api/v1/sign-in/stops path in identity-v1.json.");
        Assert.Equal(["post"], stops.EnumerateObject().Select(operation => operation.Name));
        var post = stops.GetProperty("post");
        Assert.Equal("StopRecoveryAtSignIn", post.GetProperty("operationId").GetString());
        Assert.False(post.TryGetProperty("security", out _), "POST /api/v1/sign-in/stops describes a security requirement.");
        var body = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("StopRecoveryRequest");
        Assert.Equal(["contact", "code"], body.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
        AssertResponses(post.GetProperty("responses"), bare: ["204", "400", "500"], problems: ["409", "410", "429"], validation: ["422"]);
    }

    /// <summary>
    /// <c>DELETE /api/v1/me/recoveries/pending</c> (contract.md §3.2, #283): no request body; 204, 401 and 500 with no body,
    /// 403, 404 and 409 as problem details.
    /// </summary>
    [Fact]
    public void TheDocumentDescribesTheCancelOfARecovery()
    {
        using var document = ReadDocument();

        Assert.True(document.RootElement.GetProperty("paths").TryGetProperty("/api/v1/me/recoveries/pending", out var pending), "No /api/v1/me/recoveries/pending path in identity-v1.json.");
        Assert.Equal(["delete"], pending.EnumerateObject().Select(operation => operation.Name));
        var delete = pending.GetProperty("delete");
        Assert.Equal("CancelRecovery", delete.GetProperty("operationId").GetString());
        Assert.False(delete.TryGetProperty("requestBody", out _), "DELETE /api/v1/me/recoveries/pending describes a request body.");
        AssertResponses(delete.GetProperty("responses"), bare: ["204", "401", "500"], problems: ["403", "404", "409"], validation: []);
    }

    private static void AssertResponses(JsonElement responses, string[] bare, string[] problems, string[] validation)
    {
        Assert.Equal(
            bare.Concat(problems).Concat(validation).Order(StringComparer.Ordinal),
            responses.EnumerateObject().Select(response => response.Name).Order(StringComparer.Ordinal));
        Assert.All(bare, status => Assert.False(responses.GetProperty(status).TryGetProperty("content", out _), $"The {status} describes a body."));
        Assert.All(problems, status => Assert.Equal("#/components/schemas/ProblemDetails", ProblemSchema(responses, status)));
        Assert.All(validation, status => Assert.Equal("#/components/schemas/HttpValidationProblemDetails", ProblemSchema(responses, status)));
    }

    /// <summary>
    /// <c>PUT</c> and <c>DELETE /api/v1/me/factor</c> (contract.md §3.2, #280): an optional body of <c>codes</c>, since a
    /// factor proof needs none; 200 with the ten codes or 204; 409 for an account without a factor (the maintainer's
    /// direction on #280) and 403, 410, 429 as problem details, 422 as validation problem details; 400, 401 and 500
    /// with no body.
    /// </summary>
    [Fact]
    public void TheDocumentDescribesTheReplacementAndTheRemovalOfTheFactor()
    {
        using var document = ReadDocument();

        var factor = document.RootElement.GetProperty("paths").GetProperty("/api/v1/me/factor");
        foreach (var (method, id, success) in new[] { ("put", "ReplaceFactor", "200"), ("delete", "RemoveFactor", "204") })
        {
            var operation = factor.GetProperty(method);
            Assert.Equal(id, operation.GetProperty("operationId").GetString());
            var body = operation.GetProperty("requestBody");
            Assert.False(body.TryGetProperty("required", out var required) && required.GetBoolean(), $"{method} /api/v1/me/factor requires a body.");
            Assert.Equal(
                "#/components/schemas/ChangeFactorRequest",
                body.GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString());

            var responses = operation.GetProperty("responses");
            Assert.Equal(
                new[] { success, "400", "401", "403", "409", "410", "422", "429", "500" }.Order(StringComparer.Ordinal),
                responses.EnumerateObject().Select(response => response.Name).Order(StringComparer.Ordinal));
            foreach (var status in new[] { "400", "401", "500" })
                Assert.False(responses.GetProperty(status).TryGetProperty("content", out _), $"The {status} of {method} /api/v1/me/factor describes a body.");
            foreach (var status in new[] { "403", "409", "410", "429" })
                Assert.Equal("#/components/schemas/ProblemDetails", ProblemSchema(responses, status));
            Assert.Equal("#/components/schemas/HttpValidationProblemDetails", ProblemSchema(responses, "422"));
        }

        Assert.Equal(
            "#/components/schemas/ReplaceFactorResponse",
            factor.GetProperty("put").GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json")
                .GetProperty("schema").GetProperty("$ref").GetString());
        Assert.False(factor.GetProperty("delete").GetProperty("responses").GetProperty("204").TryGetProperty("content", out _));
    }

    /// <summary>The body is the contact and the Turnstile token, both required strings that are never null (contract.md §3.1).</summary>
    [Fact]
    public void TheCodeRequestBodyIsTheContactAndTheTurnstileToken()
    {
        using var document = ReadDocument();

        var body = document.RootElement.GetProperty("paths").GetProperty("/api/v1/sign-in/codes").GetProperty("post").GetProperty("requestBody");
        Assert.True(body.GetProperty("required").GetBoolean());
        var content = body.GetProperty("content");
        Assert.Equal(["application/json"], content.EnumerateObject().Select(media => media.Name));
        var reference = content.GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString();
        Assert.Equal("#/components/schemas/RequestSignInCodeRequest", reference);

        var schema = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("RequestSignInCodeRequest");
        string[] properties = ["contact", "turnstileToken"];
        Assert.Equal(properties, schema.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(properties, schema.GetProperty("properties").EnumerateObject().Select(property => property.Name));
        foreach (var property in properties)
        {
            // A nullable string is described as a type array holding "null"; these are plain strings.
            var type = schema.GetProperty("properties").GetProperty(property).GetProperty("type");
            Assert.Equal(JsonValueKind.String, type.ValueKind);
            Assert.Equal("string", type.GetString());
        }
    }

    /// <summary>The 429 carries <c>Retry-After</c>, required, whole seconds (ADR-ARCH-057 decision 6).</summary>
    [Fact]
    public void TheCodeRequests429DescribesRetryAfter()
    {
        using var document = ReadDocument();

        var tooMany = document.RootElement.GetProperty("paths").GetProperty("/api/v1/sign-in/codes").GetProperty("post")
            .GetProperty("responses").GetProperty("429");
        Assert.True(tooMany.TryGetProperty("headers", out var headers), "The 429 of POST /api/v1/sign-in/codes describes no header.");
        Assert.Equal(["Retry-After"], headers.EnumerateObject().Select(header => header.Name));
        var retryAfter = headers.GetProperty("Retry-After");
        Assert.True(retryAfter.GetProperty("required").GetBoolean());
        Assert.Equal("integer", retryAfter.GetProperty("schema").GetProperty("type").GetString());
        Assert.Equal(1, retryAfter.GetProperty("schema").GetProperty("minimum").GetInt32());
    }

    /// <summary>
    /// The signed-in operations of contract.md §3.2 the host serves (#274): no body, no parameter, and 401 and
    /// 500 with no body (ADR-ARCH-040). This asserts these operations, not that they are the only ones.
    /// </summary>
    [Theory]
    [InlineData("/api/v1/me/means", "get", "ReadMeans", "200")]
    [InlineData("/api/v1/me/sessions/current", "delete", "EndCurrentSession", "204")]
    [InlineData("/api/v1/me/sessions/others", "delete", "EndOtherSessions", "204")]
    public void TheDocumentDescribesTheSignedInOperation(string path, string method, string operationId, string success)
    {
        using var document = ReadDocument();

        Assert.True(document.RootElement.GetProperty("paths").TryGetProperty(path, out var operations), $"No {path} path in identity-v1.json.");
        Assert.Equal([method], operations.EnumerateObject().Select(operation => operation.Name));
        var operation = operations.GetProperty(method);
        Assert.Equal(operationId, operation.GetProperty("operationId").GetString());
        Assert.False(operation.TryGetProperty("requestBody", out _), $"{path} describes a request body.");
        Assert.False(operation.TryGetProperty("parameters", out _), $"{path} describes a parameter.");
        var responses = operation.GetProperty("responses");
        Assert.Equal([success, "401", "500"], responses.EnumerateObject().Select(response => response.Name));
        foreach (var status in responses.EnumerateObject().Where(response => response.Name != "200"))
            Assert.False(status.Value.TryGetProperty("content", out _), $"The {status.Name} of {path} describes a body.");
    }

    /// <summary>The stop page, its script and its posts are no part of the API (ADR-ARCH-057 decision 9, #284).</summary>
    [Fact]
    public void TheDocumentDoesNotDescribeTheStopPage()
    {
        using var document = ReadDocument();

        Assert.DoesNotContain(document.RootElement.GetProperty("paths").EnumerateObject(), path => path.Name.StartsWith("/stop", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The pages' stylesheet and icon are no part of the API either (ADR-ARCH-091).</summary>
    [Fact]
    public void TheDocumentDoesNotDescribeThePagesStylesheetNorIcon()
    {
        using var document = ReadDocument();

        Assert.DoesNotContain(document.RootElement.GetProperty("paths").EnumerateObject(), path => path.Name is "/pages.css" or "/favicon.ico" || path.Name.StartsWith("/fonts", StringComparison.Ordinal));
    }

    /// <summary>
    /// The means are the contacts, each with its kind, its value and whether it is confirmed, all required, and the
    /// factor, null or how many of its codes remain (#278), and the pending recovery, null or its kind, what it removes
    /// and when it is due (#281).
    /// </summary>
    [Fact]
    public void TheMeansAreDescribedAsContacts()
    {
        using var document = ReadDocument();

        Assert.True(document.RootElement.GetProperty("components").GetProperty("schemas").TryGetProperty("MeansResponse", out var means), "No MeansResponse schema.");
        Assert.Equal(["contacts", "factor", "recovery"], means.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
        var factor = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("FactorResponse");
        Assert.Equal(["codesRemaining"], factor.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
        var recovery = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("PendingRecoveryResponse");
        Assert.Equal(["kind", "removes", "dueAt"], recovery.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
        var contact = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("ContactResponse");
        string[] properties = ["kind", "value", "confirmed"];
        Assert.Equal(properties, contact.GetProperty("required").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(properties, contact.GetProperty("properties").EnumerateObject().Select(property => property.Name));
    }

    private static string? ProblemSchema(JsonElement responses, string status) =>
        responses.GetProperty(status).GetProperty("content").GetProperty("application/problem+json")
            .GetProperty("schema").GetProperty("$ref").GetString();

    private static JsonDocument ReadDocument()
    {
        var path = typeof(OpenApiDocumentTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "OpenApiDocumentPath")
            .Value!;

        return JsonDocument.Parse(File.ReadAllText(path));
    }
}
