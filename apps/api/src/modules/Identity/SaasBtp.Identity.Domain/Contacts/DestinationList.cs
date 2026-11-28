using System.Collections.ObjectModel;
using System.Globalization;
using MicroKit.Domain.ValueObjects;
using MicroKit.Result;
using PhoneNumbers;

namespace SaasBtp.Identity.Domain.Contacts;

/// <summary>
/// The country calling codes a phone number may have to be read as a contact (ADR-ARCH-055
/// decision 2): a setting, <c>+225</c> in production, <c>+225</c> and <c>+33</c> in staging. A
/// number of another country is refused when it is read, before any code is requested. Built only
/// through <see cref="Create"/>, so every instance holds at least one code that libphonenumber
/// knows. Two lists of the same codes are equal.
/// </summary>
public sealed record DestinationList : IValueObject
{
    /// <summary>libphonenumber's region of a code assigned to no country.</summary>
    private const string UnknownRegion = "ZZ";

    /// <summary>libphonenumber's region of a non-geographic code (UN M.49 "World").</summary>
    private const string NonGeographicRegion = "001";

    private readonly int[] _countryCodes;

    private DestinationList(int[] countryCodes)
    {
        _countryCodes = countryCodes;
        CountryCodes = Array.AsReadOnly(countryCodes);
    }

    /// <summary>
    /// The country calling codes of the list, ascending, each once; a read-only view, so that
    /// nothing outside the list can change the order <see cref="Contains"/> searches in.
    /// </summary>
    public ReadOnlyCollection<int> CountryCodes { get; }

    /// <summary>Whether a number of <paramref name="countryCode"/> may be read as a contact.</summary>
    /// <param name="countryCode">A country calling code, without its <c>+</c>.</param>
    /// <returns>Whether the code is on the list.</returns>
    public bool Contains(int countryCode) => Array.BinarySearch(_countryCodes, countryCode) >= 0;

    /// <summary>
    /// Reads the list from its entries, each <c>+</c> then the digits of a country calling code,
    /// white space around ignored (<c>+225</c>), the first digit never <c>0</c>. An entry written
    /// otherwise, a code libphonenumber assigns to no country, or a non-geographic code (region
    /// <c>001</c>: <c>+800</c>, <c>+881</c>, <c>+882</c> and the like, which are not countries),
    /// refuses the whole list, as does a list with no entry: a setting that cannot be read is never
    /// read as a narrower one.
    /// </summary>
    /// <param name="entries">The entries of the setting; null counts as none.</param>
    /// <returns>The list, or <see cref="ContactErrors.InvalidDestinations"/>.</returns>
    public static Result<DestinationList> Create(IEnumerable<string?>? entries)
    {
        if (entries is null)
            return ContactErrors.InvalidDestinations;

        var phones = PhoneNumberUtil.GetInstance();
        var codes = new SortedSet<int>();
        foreach (var entry in entries)
        {
            var trimmed = entry?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length is < 2 or > 4 || trimmed[0] != '+'
                || trimmed[1] == '0'
                || trimmed.AsSpan(1).ContainsAnyExceptInRange('0', '9')
                || !int.TryParse(trimmed.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var code)
                || phones.GetRegionCodeForCountryCode(code) is UnknownRegion or NonGeographicRegion)
            {
                return ContactErrors.InvalidDestinations;
            }

            codes.Add(code);
        }

        if (codes.Count == 0)
            return ContactErrors.InvalidDestinations;

        return new DestinationList([.. codes]);
    }

    /// <inheritdoc />
    public bool Equals(DestinationList? other) =>
        other is not null && _countryCodes.AsSpan().SequenceEqual(other._countryCodes);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var code in _countryCodes)
            hash.Add(code);
        return hash.ToHashCode();
    }

    /// <inheritdoc />
    public override string ToString() => string.Join(", ", _countryCodes.Select(code => "+" + code.ToString(CultureInfo.InvariantCulture)));
}
