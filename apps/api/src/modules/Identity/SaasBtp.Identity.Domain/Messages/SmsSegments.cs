using System.Globalization;
using MicroKit.Domain.ValueObjects;

namespace SaasBtp.Identity.Domain.Messages;

/// <summary>The encoding an SMS is sent in: GSM-7, or UCS-2 when one of its characters is outside GSM-7.</summary>
public enum SmsEncoding
{
    /// <summary>GSM-7: 7 bits a character, an extension character taking two.</summary>
    Gsm7 = 1,

    /// <summary>UCS-2: 16 bits a UTF-16 code unit.</summary>
    Ucs2 = 2,
}

/// <summary>The encoding of an SMS and the number of segments it is sent, and billed, in.</summary>
/// <param name="Encoding">The encoding its characters require.</param>
/// <param name="Segments">The number of segments, at least 1.</param>
public sealed record SmsCount(SmsEncoding Encoding, int Segments) : IValueObject;

/// <summary>
/// The count of an SMS's segments, as Twilio's documentation states it (contract.md section 7, "counts
/// its segments with the encoding its characters require as Twilio's documentation states it").
/// </summary>
/// <remarks>
/// <para>
/// Read on 2026-11-29:
/// </para>
/// <list type="bullet">
/// <item><description>
/// https://www.twilio.com/docs/glossary/what-is-gsm-7-character-encoding (modified 2025-12-09): the GSM-7
/// character map, <see cref="Basic"/> here; "Some characters, such as `{` and `]`, need an escape
/// character. These escape characters count as two characters in a GSM-7-encoded message."
/// </description></item>
/// <item><description>
/// https://www.twilio.com/docs/glossary/what-is-ucs-2-character-encoding (modified 2026-08-13): "If you
/// include *any* non GSM-7 characters in your message body, we will automatically fall back to UCS-2
/// encoding"; a message of one segment holds 70 characters; a 6-byte User Data Header on each segment
/// of a longer one leaves "153 GSM-7 characters or 67 UCS-2 characters".
/// </description></item>
/// <item><description>
/// https://www.twilio.com/docs/glossary/what-sms-character-limit (modified 2026-09-16): GSM-7, 160 in
/// one segment and 153 per segment beyond; UCS-2, 70 and 67; "Twilio bills SMS per message segment
/// sent". Smart Encoding, which replaces some characters with GSM-7 ones, is a feature to "turn on":
/// it is not counted here, and the delivery does not turn it on.
/// </description></item>
/// </list>
/// <para>
/// Those pages list no extension table and do not say whether a character may be split across two
/// segments. Both come from the Twilio Message Segment Calculator they link
/// (https://github.com/TwilioDevEd/message-segment-calculator, branch main, read the same day):
/// <c>src/libs/UnicodeToGSM.ts</c> maps the ten characters of <see cref="Extension"/> to two code
/// units each; <c>src/libs/SegmentedMessage.ts</c> moves a character whole to a new segment when it
/// does not fit (<c>if (currentSegment.freeSizeInBits() &lt; encodedChar.sizeInBits())
/// segments.push(new Segment(true))</c>), so neither an escaped character nor a character of two
/// UTF-16 units is split; it packs a UCS-2 text grapheme by grapheme, a character outside the Basic
/// Multilingual Plane counting two units, and splits a CR LF pair into its two characters. Smart
/// encoding is off by default there too.
/// </para>
/// </remarks>
public static class SmsSegments
{
    /// <summary>GSM-7's characters of one septet, Twilio's character map without the escape (0x1B).</summary>
    internal const string Basic =
        "@£$¥èéùìòÇ\nØø\rÅå"
        + "Δ_ΦΓΛΩΠΨΣΘΞÆæßÉ"
        + " !\"#¤%&'()*+,-./"
        + "0123456789:;<=>?"
        + "¡ABCDEFGHIJKLMNO"
        + "PQRSTUVWXYZÄÖÑÜ§"
        + "¿abcdefghijklmno"
        + "pqrstuvwxyzäöñüà";

    /// <summary>GSM-7's extension characters, each an escape and a septet: two septets.</summary>
    internal const string Extension = "\f^{}\\[]~|€";

    private const int SingleGsm7 = 160;
    private const int PerSegmentGsm7 = 153;
    private const int SingleUcs2 = 70;
    private const int PerSegmentUcs2 = 67;

    /// <summary>Counts the segments of <paramref name="text"/>.</summary>
    /// <param name="text">The text as it is sent; not empty.</param>
    /// <returns>The encoding its characters require, and its segments.</returns>
    /// <exception cref="ArgumentException"><paramref name="text"/> is empty.</exception>
    public static SmsCount Count(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);

        return IsGsm7(text)
            ? new SmsCount(SmsEncoding.Gsm7, Segments(text.Select(c => Extension.Contains(c, StringComparison.Ordinal) ? 2 : 1), SingleGsm7, PerSegmentGsm7))
            : new SmsCount(SmsEncoding.Ucs2, Segments(Ucs2Units(text), SingleUcs2, PerSegmentUcs2));
    }

    /// <summary>Whether every character of <paramref name="text"/> is in GSM-7's basic set or its extension.</summary>
    internal static bool IsGsm7(string text) =>
        text.All(c => Basic.Contains(c, StringComparison.Ordinal) || Extension.Contains(c, StringComparison.Ordinal));

    /// <summary>The UTF-16 units of each grapheme of <paramref name="text"/>, a CR LF pair as two.</summary>
    private static IEnumerable<int> Ucs2Units(string text)
    {
        var graphemes = StringInfo.GetTextElementEnumerator(text);
        while (graphemes.MoveNext())
        {
            var grapheme = graphemes.GetTextElement();
            if (grapheme == "\r\n")
            {
                yield return 1;
                yield return 1;
            }
            else
            {
                yield return grapheme.Length;
            }
        }
    }

    /// <summary>
    /// The segments of characters of the given sizes: one if they fit <paramref name="single"/>;
    /// otherwise segments of <paramref name="perSegment"/>, each character whole in one of them, but a
    /// character longer than a segment, and no segment empty.
    /// </summary>
    private static int Segments(IEnumerable<int> sizes, int single, int perSegment)
    {
        var all = sizes.ToList();
        if (all.Sum() <= single)
            return 1;

        var segments = 0;
        var used = 0;
        foreach (var size in all)
        {
            if (used > 0 && used + size > perSegment)
            {
                segments++;
                used = 0;
            }

            used += size;

            // A character longer than a whole segment, a grapheme of more than 67 UTF-16 units, cannot
            // be sent whole in one: it fills segments by units.
            while (used > perSegment)
            {
                segments++;
                used -= perSegment;
            }
        }

        return used > 0 ? segments + 1 : segments;
    }
}
