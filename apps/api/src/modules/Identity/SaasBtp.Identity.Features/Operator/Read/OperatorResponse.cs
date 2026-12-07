using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Features.Operator.Read;

/// <summary>
/// The body of <c>GET /api/v1/operator</c>'s 200 (contract.md §3.1): the operator's <c>phone</c>, in
/// E.164, and <c>email</c>, both required.
/// </summary>
/// <param name="Phone">The operator's phone number, <c>{tél}</c> of the notices.</param>
/// <param name="Email">The operator's e-mail address, <c>{e-mail}</c> of the notices.</param>
internal sealed record OperatorResponse(string Phone, string Email)
{
    /// <summary>The representation of the operator's contact in <paramref name="settings"/>.</summary>
    public static OperatorResponse Of(MessageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new(settings.OperatorPhone, settings.OperatorEmail);
    }
}
