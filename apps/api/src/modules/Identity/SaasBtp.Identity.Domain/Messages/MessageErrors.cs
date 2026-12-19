using MicroKit.Result;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>The errors of the values a message is rendered with (contract.md section 7).</summary>
public static class MessageErrors
{
    /// <summary>
    /// A configured placeholder that cannot be used (ADR-ARCH-050 decision 1, contract.md section 7):
    /// the platform's name over 12 characters, the operator's phone number not a valid number written
    /// in E.164 or over 16 characters, the operator's address not one bare address with a domain of
    /// RFC 5321 or over 25 characters, the identity host's origin not an https origin in its canonical
    /// form, or any of them empty, with white space around, or holding a control, invisible or
    /// line-breaking character.
    /// </summary>
    public static readonly Error InvalidSettings = Error.Validation(
        ErrorCode.From("IDENTITY.MESSAGES.SETTINGS_INVALID"),
        "The platform's name (at most 12 characters), the operator's phone number in E.164 (at most 16) and e-mail address (at most 25), and the identity host's https origin (at most 22) must be set.");

    /// <summary>
    /// A stop link that cannot be sent (contract.md section 7, ADR-ARCH-057 decision 10): empty, over
    /// 50 characters, or not the address of the identity host's stop page carrying its secret in the
    /// fragment.
    /// </summary>
    public static readonly Error InvalidStopLink = Error.Validation(
        ErrorCode.From("IDENTITY.MESSAGES.STOP_LINK_INVALID"),
        "The stop link must be the identity host's stop page, /stop#<secret>, of at most 50 characters.");

    /// <summary>
    /// A requester's page that cannot be sent (contract.md sections 3.4 and 7): empty, over 40
    /// characters, or not the address of the identity host's page <c>/assisted</c>.
    /// </summary>
    public static readonly Error InvalidRequesterPage = Error.Validation(
        ErrorCode.From("IDENTITY.MESSAGES.REQUESTER_PAGE_INVALID"),
        "The requester's page must be the identity host's /assisted, of at most 40 characters.");
}
