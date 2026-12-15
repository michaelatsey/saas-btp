using System.Text.Json;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.OperatorConsole;

/// <summary>
/// The console's operations (ADR-ARCH-050 decision 2, ADR-ARCH-074): it reads what the browser posted and
/// calls the sign-in and enrolment ports. Every refusal is the same <see langword="false"/> or
/// <see langword="null"/>, whatever refused it.
/// </summary>
internal sealed class ConsoleHandler(IConsoleSignInStore signIn, IOperatorEnrolmentStore enrolment)
{
    /// <summary>The longest secret read: 43 base64url characters encode its 256 bits.</summary>
    private const int MaxSecretLength = 64;

    /// <summary>The request options of a sign-in.</summary>
    public Task<string> SignInOptionsAsync(CancellationToken cancellationToken) =>
        signIn.RequestOptionsAsync(cancellationToken);

    /// <summary>Signs an operator in with the posted credential, the body itself.</summary>
    public async Task<bool> SignInAsync(string body, CancellationToken cancellationToken) =>
        IsObject(body) && await signIn.SignInAsync(body, cancellationToken).ConfigureAwait(false);

    /// <summary>Ends the console session.</summary>
    public Task SignOutAsync() => signIn.SignOutAsync();

    /// <summary>The creation options of an enrolment, the body <c>{"secret": ...}</c>.</summary>
    public async Task<string?> EnrolOptionsAsync(string body, CancellationToken cancellationToken) =>
        Read(body) is { Secret: { } secret }
            ? await enrolment.CreationOptionsAsync(secret, cancellationToken).ConfigureAwait(false)
            : null;

    /// <summary>Enrols a passkey, the body <c>{"secret": ..., "credential": {...}}</c>.</summary>
    public async Task<bool> EnrolAsync(string body, CancellationToken cancellationToken) =>
        Read(body) is { Secret: { } secret, Credential: { } credential }
        && await enrolment.EnrolAsync(secret, credential, cancellationToken).ConfigureAwait(false);

    private static bool IsObject(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The secret, when it is a string of a plausible length, and the credential's raw JSON, when it is an object.</summary>
    private static (string? Secret, string? Credential)? Read(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var secret = root.TryGetProperty("secret", out var value) && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 and <= MaxSecretLength } read
                    ? read
                    : null;
            var credential = root.TryGetProperty("credential", out var posted) && posted.ValueKind == JsonValueKind.Object
                ? posted.GetRawText()
                : null;
            return (secret, credential);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
