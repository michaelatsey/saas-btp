using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// INV-ACCESS-10's uniqueness is on the normalized value, so two writings of one contact must
/// always read to one normalized value (ADR-ARCH-052 decision 4). The writings are drawn from what
/// ADR-ARCH-052 states: an Ivorian mobile number, <c>0[157]</c> then 8 digits (libphonenumber's
/// metadata), with or without <c>+225</c> or <c>00225</c>, its pairs of digits separated by
/// spaces, dots, dashes or nothing, white space around; an e-mail address of ASCII letters and
/// digits whose letters change case, white space around. Only ASCII letters change case: letters
/// whose upper-invariant forms merge distinct addresses are outside "differing only by letter case".
/// </summary>
public sealed class OneNormalizedValueProperties
{
    private const int Cases = 300;

    private static readonly char[] Operators = ['1', '5', '7'];

    private static readonly string[] Prefixes = ["", "+225", "+225 ", "00225", "00225 ", "(+225) "];

    private static readonly string[] Separators = ["", " ", ".", "-"];

    private static readonly string[] Around = ["", " ", "\t", "  "];

    private const string Alphanumeric = "abcdefghijklmnopqrstuvwxyz0123456789";

    [Property(MaxTest = Cases)]
    public Property INV_ACCESS_10_TwoWritingsOfOneMobileNumberGiveOneNormalizedValue(
        byte operatorIndex, uint subscriber, uint firstForm, uint secondForm)
    {
        var national = "0" + Operators[operatorIndex % Operators.Length]
            + (subscriber % 100_000_000).ToString("D8", System.Globalization.CultureInfo.InvariantCulture);
        var reader = Readers.InProduction();

        var first = Write(national, firstForm);
        var second = Write(national, secondForm);
        var a = reader.Read(first);
        var b = reader.Read(second);

        return (a.IsSuccess && b.IsSuccess
                && a.Value.NormalizedValue == b.Value.NormalizedValue
                && a.Value.NormalizedValue == "+225" + national)
            .Label($"'{first}' and '{second}' -> {Show(a)} and {Show(b)}");
    }

    [Property(MaxTest = Cases)]
    public Property INV_ACCESS_10_TwoWritingsOfOneAddressGiveOneNormalizedValue(
        NonEmptyArray<byte> local, NonEmptyArray<byte> domain, ulong firstCase, ulong secondCase, byte firstAround, byte secondAround)
    {
        var address = Address(local.Get) + "@" + Address(domain.Get) + ".ci";
        var reader = Readers.InProduction();

        var first = Pad(Recase(address, firstCase), firstAround);
        var second = Pad(Recase(address, secondCase), secondAround);
        var a = reader.Read(first);
        var b = reader.Read(second);

        return (a.IsSuccess && b.IsSuccess
                && a.Value.NormalizedValue == b.Value.NormalizedValue
                && a.Value.Value == first.Trim()
                && b.Value.Value == second.Trim())
            .Label($"'{first}' and '{second}' -> {Show(a)} and {Show(b)}");
    }

    private static string Show(MicroKit.Result.Result<Contacts.Contact> result) =>
        result.IsSuccess ? $"'{result.Value.NormalizedValue}'" : "refused";

    /// <summary>One writing of <paramref name="national"/>, chosen by <paramref name="form"/>.</summary>
    private static string Write(string national, uint form)
    {
        var prefix = Prefixes[form % Prefixes.Length];
        var separator = Separators[(form / 8) % Separators.Length];
        var around = Around[(form / 32) % Around.Length];

        var pairs = Enumerable.Range(0, national.Length / 2).Select(i => national.Substring(i * 2, 2));
        return around + prefix + string.Join(separator, pairs) + around;
    }

    private static string Address(byte[] bytes) =>
        new([.. bytes.Take(20).Select(b => Alphanumeric[b % Alphanumeric.Length])]);

    private static string Recase(string address, ulong mask)
    {
        var builder = new StringBuilder(address.Length);
        for (var i = 0; i < address.Length; i++)
        {
            var upper = ((mask >> (i % 64)) & 1) == 1;
            builder.Append(upper ? char.ToUpperInvariant(address[i]) : address[i]);
        }

        return builder.ToString();
    }

    private static string Pad(string address, byte around)
    {
        var padding = Around[around % Around.Length];
        return padding + address + padding;
    }
}
