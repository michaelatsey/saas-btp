using System.Collections.Concurrent;
using SaasBtp.Identity.Domain.Contacts;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Notices;

/// <summary>The phone numbers of <see cref="NoticeBench"/>: contacts are unique across the database the test classes share (#513).</summary>
public sealed class NoticeBenchTests
{
    private const int Calls = 10_000;

    [Fact]
    public void NoTwoNewPhonesOfARunAreTheSameNumber() => AssertDistinct(NoticeBench.NewPhone);

    [Fact]
    public void NoTwoNewFrancePhonesOfARunAreTheSameNumber() => AssertDistinct(NoticeBench.NewFrancePhone);

    /// <summary>Calls <paramref name="next"/> from several threads, as test classes running at once do.</summary>
    private static void AssertDistinct(Func<Contact> next)
    {
        var numbers = new ConcurrentBag<string>();

        Parallel.For(0, Calls, _ => numbers.Add(next().NormalizedValue));

        Assert.Equal(Calls, numbers.Distinct(StringComparer.Ordinal).Count());
    }
}
