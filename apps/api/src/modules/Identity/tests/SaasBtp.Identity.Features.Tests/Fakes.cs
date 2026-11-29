using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Codes.Issue;
using SaasBtp.Identity.Features.Codes.Verify;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The hasher port: each hash it makes is an opaque token that holds nothing of the code, and it
/// records the code behind each token, so that a test can tell what the challenge holds and
/// <see cref="Matches"/> compares as a real hasher would.
/// </summary>
internal sealed class FakeCodeHasher : ICodeHasher
{
    private readonly Dictionary<string, string> _made = new(StringComparer.Ordinal);

    /// <summary>Every hash made, with the code it was made from.</summary>
    public IReadOnlyDictionary<string, string> Made => _made;

    public string Hash(string code)
    {
        var hash = "hash-" + (_made.Count + 1).ToString(CultureInfo.InvariantCulture);
        _made.Add(hash, code);
        return hash;
    }

    public bool Matches(string hash, string code) =>
        _made.TryGetValue(hash, out var made) && string.Equals(made, code, StringComparison.Ordinal);
}

/// <summary>
/// One contact's challenge with its two handlers on one fake clock and one fake hasher, the way a
/// unit of work of the identity host will hold them: the challenge is given to each handler.
/// </summary>
internal sealed class Bench
{
    /// <summary>The instant the challenge is opened at, and the first code asked.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 29, 8, 0, 0, TimeSpan.Zero);

    /// <summary>P1 of acceptance.md, a mobile number of Côte d'Ivoire, read as ADR-ARCH-052 states.</summary>
    public static readonly Contact P1 = new ContactReader(
            DestinationList.Create(["+225"]).Value,
            _ => throw new InvalidOperationException("A phone number is never normalized as an e-mail address."))
        .Read("+2250747318432").Value;

    public Bench()
    {
        Challenge = CodeChallenge.Open(P1, Start);
        Issuer = new IssueCodeHandler(Clock, Hasher);
        Verifier = new VerifyCodeHandler(Clock, Hasher);
    }

    public FakeTimeProvider Clock { get; } = new(Start);

    public FakeCodeHasher Hasher { get; } = new();

    public CodeChallenge Challenge { get; }

    public IssueCodeHandler Issuer { get; }

    public VerifyCodeHandler Verifier { get; }

    /// <summary>Asks for a code now.</summary>
    public IssueCodeOutcome Ask() => Issuer.Handle(Challenge);

    /// <summary>Asks for a code now and returns its digits; the request must be accepted.</summary>
    public string Send() => Assert.IsType<IssueCodeOutcome.Sent>(Ask()).Code.Value;

    /// <summary>Enters <paramref name="entered"/> now.</summary>
    public VerifyCodeOutcome Enter(string? entered) => Verifier.Handle(Challenge, entered);

    /// <summary>Moves the clock forward.</summary>
    public void Wait(TimeSpan duration) => Clock.Advance(duration);

    /// <summary>A well-formed code other than <paramref name="code"/>.</summary>
    public static string Other(string code) =>
        ((int.Parse(code, CultureInfo.InvariantCulture) + 1) % 100_000_000).ToString("D8", CultureInfo.InvariantCulture);

    /// <summary>Enters <paramref name="count"/> wrong codes, each answered wrong.</summary>
    public void EnterWrong(string code, int count)
    {
        for (var i = 0; i < count; i++)
        {
            Assert.IsType<VerifyCodeOutcome.Wrong>(Enter(Other(code)));
        }
    }
}
