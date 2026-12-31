using MicroKit.Result;

namespace SaasBtp.Site.Domain.Sites;

/// <summary>What is wrong with a name given to a site, as rule BP006-R4 measures it.</summary>
public static class SiteNameErrors
{
    /// <summary>The name is empty once the white space around it is removed.</summary>
    public static readonly Error Missing = Error.Validation(
        ErrorCode.From("SITE.NAME.MISSING"),
        "The name of the site is missing.");

    /// <summary>The name holds more Unicode scalar values than the limit, once trimmed.</summary>
    public static readonly Error TooLong = Error.Validation(
        ErrorCode.From("SITE.NAME.TOO_LONG"),
        "The name of the site is too long.");
}
