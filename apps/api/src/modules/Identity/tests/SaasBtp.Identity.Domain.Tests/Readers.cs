using Microsoft.AspNetCore.Identity;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Domain.Tests;

/// <summary>
/// The readers the tests use: the destination lists of ADR-ARCH-055 decision 2, and the normalizer
/// ADR-ARCH-052 decision 3 names, ASP.NET Core Identity's <see cref="UpperInvariantLookupNormalizer"/>.
/// </summary>
internal static class Readers
{
    public static readonly string[] Production = ["+225"];

    public static readonly string[] Staging = ["+225", "+33"];

    private static readonly UpperInvariantLookupNormalizer Normalizer = new();

    /// <summary>The reader with the production list (<c>+225</c>).</summary>
    public static ContactReader InProduction() => With(Production);

    /// <summary>The reader with the staging list (<c>+225</c> and <c>+33</c>).</summary>
    public static ContactReader InStaging() => With(Staging);

    /// <summary>What Identity's normalizer gives for <paramref name="email"/>.</summary>
    public static string? NormalizeEmail(string email) => Normalizer.NormalizeEmail(email);

    private static ContactReader With(string[] destinations)
    {
        return new ContactReader(DestinationList.Create(destinations).Value, NormalizeEmail);
    }
}
