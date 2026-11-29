using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The messages of BP-002's contract.md section 7, read from the contract itself (copied into the
/// test output by the project file): the SMS table with its segment counts, the two e-mail footers
/// and the stop-link sentence.
/// </summary>
internal static class ContractMessages
{
    private static readonly Lazy<string> Text = new(() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "BP-002-contract.md")));

    /// <summary>The SMS table's rows, in the contract's order, which is the order of <see cref="MessageKind"/>.</summary>
    public static readonly MessageKind[] Order =
    [
        MessageKind.Code,
        MessageKind.StopCode,
        MessageKind.ContactAdded,
        MessageKind.ContactRemoved,
        MessageKind.ContactChanged,
        MessageKind.FactorRegistered,
        MessageKind.FactorReplaced,
        MessageKind.FactorRemoved,
        MessageKind.RecoveryRequestedWithStopLink,
        MessageKind.RecoveryRequestedCancelOnly,
        MessageKind.AssistedRecoveryRequested,
        MessageKind.RecoveryTookEffect,
        MessageKind.RecoveryStopped,
        MessageKind.RecoveryCancelled,
        MessageKind.RecoveryDidNotTakeEffect,
        MessageKind.AccountEnded,
        MessageKind.AssistedRequestCode,
    ];

    /// <summary>The whole contract.</summary>
    public static string Contract => Text.Value;

    /// <summary>The SMS text and segment count section 7 states for <paramref name="kind"/>.</summary>
    public static (string Text, int Segments) Sms(MessageKind kind) => SmsRows()[Array.IndexOf(Order, kind)];

    /// <summary>The rows of the SMS table, in order: the text between its backticks, and its segments.</summary>
    public static IReadOnlyList<(string Text, int Segments)> SmsRows()
    {
        var lines = Contract.Split('\n');
        var header = Array.FindIndex(lines, l => l.StartsWith("| Message | Text | Segments |", StringComparison.Ordinal));
        if (header < 0)
            throw new InvalidOperationException("The SMS table of contract.md section 7 was not found.");

        var rows = new List<(string, int)>();
        for (var i = header + 2; i < lines.Length && lines[i].StartsWith('|'); i++)
        {
            var cells = lines[i].Trim().Trim('|').Split('|');
            var text = cells[1].Trim();
            if (!text.StartsWith('`') || !text.EndsWith('`'))
                throw new InvalidOperationException($"Row {i + 1} of contract.md has no text in backticks.");

            rows.Add((text[1..^1], int.Parse(cells[2].Trim(), System.Globalization.CultureInfo.InvariantCulture)));
        }

        return rows;
    }

    /// <summary>The notice footer: the first quotation block after the e-mail subjects.</summary>
    public static string NoticeFooter => Quotations()[0];

    /// <summary>The code messages' footer: the second quotation block.</summary>
    public static string CodeFooter => Quotations()[1];

    /// <summary>The sentence a pending recovery's notice with a stop link adds, without its guillemets.</summary>
    public static string StopLinkSentence
    {
        get
        {
            const string Lead = "A notice of a pending recovery with the stop link adds: « ";
            var joined = string.Join(' ', Section7().Split('\n').Select(l => l.Trim()));
            var start = joined.IndexOf(Lead, StringComparison.Ordinal) + Lead.Length;
            return joined[start..joined.IndexOf(" »", start, StringComparison.Ordinal)];
        }
    }

    /// <summary>
    /// The e-mail subject section 7 assigns to <paramref name="kind"/>: its paragraph lists the
    /// subjects in the order of the SMS table, the two "recovery requested" kinds sharing one
    /// (« Récupération demandée », "with the stop link or cancel only").
    /// </summary>
    public static string Subject(MessageKind kind)
    {
        var joined = string.Join(' ', Section7().Split('\n').Select(l => l.Trim()));
        var start = joined.IndexOf("Each message has its subject", StringComparison.Ordinal);
        var end = joined.IndexOf("The body is the SMS text", start, StringComparison.Ordinal);
        var subjects = System.Text.RegularExpressions.Regex.Matches(joined[start..end], "« (.+?) »")
            .Select(m => m.Groups[1].Value)
            .ToList();
        if (subjects.Count != 16)
            throw new InvalidOperationException($"Section 7 lists {subjects.Count} subjects, not 16.");

        var row = Array.IndexOf(Order, kind);
        var shared = Array.IndexOf(Order, MessageKind.RecoveryRequestedCancelOnly);
        return subjects[row < shared ? row : row - 1];
    }

    /// <summary>Section 7 of the contract, up to section 8.</summary>
    public static string Section7()
    {
        var start = Contract.IndexOf("## 7. Messages", StringComparison.Ordinal);
        var end = Contract.IndexOf("## 8. ", start, StringComparison.Ordinal);
        return Contract[start..end];
    }

    /// <summary>Each quotation block of section 7, its lines joined by a space, without the <c>&gt; </c>.</summary>
    private static List<string> Quotations()
    {
        var blocks = new List<string>();
        var current = new List<string>();
        foreach (var line in Section7().Split('\n'))
        {
            if (line.StartsWith("> ", StringComparison.Ordinal))
            {
                current.Add(line[2..].Trim());
            }
            else if (current.Count > 0)
            {
                blocks.Add(string.Join(' ', current));
                current.Clear();
            }
        }

        return blocks;
    }
}
