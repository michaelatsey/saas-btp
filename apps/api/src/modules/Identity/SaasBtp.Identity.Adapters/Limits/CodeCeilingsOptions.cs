using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.Limits;

/// <summary>
/// The daily ceilings of code requests per route (ADR-ARCH-055 decision 5), settings of the identity
/// host and not secrets: <c>CodeCeilings__Sms</c> (200 when unset) and <c>CodeCeilings__Email</c> (1,000
/// when unset), each a positive whole number, checked when the host starts, naming the setting.
/// </summary>
/// <remarks>
/// A change takes effect at the host's next start, on the day's count as it stands: a raised ceiling
/// counts further and keeps the thresholds already reached; a lowered one refuses the next request when
/// the count is at or over it, and that refusal marks the thresholds it reaches.
/// </remarks>
internal sealed class CodeCeilingsOptions
{
    public const string Section = "CodeCeilings";

    /// <summary>ADR-ARCH-055 decision 5's ceiling of SMS codes a day.</summary>
    public const int DefaultSms = 200;

    /// <summary>ADR-ARCH-055 decision 5's ceiling of e-mail codes a day.</summary>
    public const int DefaultEmail = 1000;

    public const string SmsRule = "CodeCeilings:Sms must be a positive whole number.";

    public const string EmailRule = "CodeCeilings:Email must be a positive whole number.";

    public int Sms { get; set; } = DefaultSms;

    public int Email { get; set; } = DefaultEmail;

    /// <summary>The ceiling of <paramref name="route"/>.</summary>
    public int Of(ContactKind route) => route switch
    {
        ContactKind.Phone => Sms,
        ContactKind.Email => Email,
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, null),
    };
}
