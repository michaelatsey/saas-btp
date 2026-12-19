using System.Text.RegularExpressions;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The screen texts of BP-002's contract.md section 7, read from the contract itself (copied into the test output
/// by the project file).
/// </summary>
internal static partial class ContractScreenTexts
{
    private const string Header = "| Where | Shown by | Text |";

    private static readonly Lazy<string[]> Lines = new(() =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "BP-002-contract.md")));

    /// <summary>
    /// The texts of the one row whose "Where" cell starts with <paramref name="where"/>: what its "Text" cell holds
    /// between guillemets, in order.
    /// </summary>
    public static IReadOnlyList<string> Of(string where)
    {
        var header = Array.IndexOf(Lines.Value, Header);
        if (header < 0)
            throw new InvalidOperationException("The screen texts of contract.md section 7 were not found.");

        var rows = Lines.Value
            .Skip(header + 2)
            .TakeWhile(line => line.StartsWith('|'))
            .Select(line => line.Trim().Trim('|').Split('|', StringSplitOptions.TrimEntries))
            .Where(cells => cells[0].StartsWith(where, StringComparison.Ordinal))
            .ToList();
        if (rows.Count != 1)
            throw new InvalidOperationException($"contract.md section 7 has {rows.Count} screen text rows starting with \"{where}\", not 1.");

        return [.. Guillemets().Matches(rows[0][2]).Select(match => match.Groups[1].Value)];
    }

    [GeneratedRegex("« (.+?) »")]
    private static partial Regex Guillemets();
}
