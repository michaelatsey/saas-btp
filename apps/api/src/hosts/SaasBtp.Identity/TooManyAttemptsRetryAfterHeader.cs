using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace SaasBtp.Identity;

/// <summary>
/// Describes the <c>Retry-After</c> header of every 429 response in the identity host's OpenAPI document
/// (ADR-ARCH-057 decision 6: a lock or a limit answers 429 with RFC 9110's <c>Retry-After</c>), as
/// delta-seconds, at least 1 (#395). <c>Produces</c> describes no header. It lives in the host, so that
/// no module references the OpenAPI package (ADR-ARCH-034 decision 1), as the API host's
/// <c>CreatedLocationHeader</c> does.
/// </summary>
internal static class TooManyAttemptsRetryAfterHeader
{
    public const string Name = "Retry-After";

    public static Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.Responses?.TryGetValue("429", out var tooMany) == true && tooMany is OpenApiResponse response)
        {
            response.Headers ??= new Dictionary<string, IOpenApiHeader>(StringComparer.Ordinal);
            response.Headers[Name] = new OpenApiHeader
            {
                Description = "The whole seconds after which a request may be accepted, at least 1.",
                Required = true,
                Schema = new OpenApiSchema { Type = JsonSchemaType.Integer, Minimum = "1" },
            };
        }

        return Task.CompletedTask;
    }
}
