using System.Globalization;
using MicroKit.Result;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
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
/// The delivery port's fake (BP-002 contract.md section 9: "Messages are delivered through a fake of
/// the delivery port; the test reads what was sent, and to whom"): it records each send, the contact
/// and the message, in order, and answers each with an identifier of its own (<c>fake-1</c>,
/// <c>fake-2</c>, ...) or with the failure a test sets. What it recorded is read as sent with
/// <see cref="Renderer"/>, on the settings of the test.
/// </summary>
internal sealed class FakeMessageDelivery : IMessageDelivery
{
    private readonly List<(Contact To, Message Message)> _sent = [];

    /// <summary>The settings the fake renders with.</summary>
    public static readonly MessageSettings Settings =
        MessageSettings.Create("SaaS BTP", "+2252722204000", "operateur@saasbtp.ci", "https://id.saasbtp.ci").Value;

    /// <summary>Every message sent, and to whom, in order.</summary>
    public IReadOnlyList<(Contact To, Message Message)> Sent => _sent;

    /// <summary>The renderer of <see cref="Settings"/>, to read a recorded message as sent.</summary>
    public MessageRenderer Renderer { get; } = new(Settings);

    /// <summary>The failure every later send answers, or null for a success.</summary>
    public Error? Failure { get; set; }

    public Task<Result<SentMessage>> SendAsync(Contact to, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();

        _sent.Add((to, message));
        Result<SentMessage> result = Failure is { } failure
            ? failure
            : new SentMessage("fake-" + _sent.Count.ToString(CultureInfo.InvariantCulture));
        return Task.FromResult(result);
    }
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

/// <summary>
/// The limit on code tries per client address (ADR-ARCH-076), as a list of the places taken: a reservation is
/// refused once <see cref="Limit"/> places are taken, with <see cref="RetryAt"/>; a freed one leaves the list.
/// </summary>
internal sealed class FakeCodeTryLimit : ICodeTryLimit
{
    private readonly List<CodeTryReservation.Reserved> _taken = [];

    /// <summary>The places the fake grants; the limit's own by default.</summary>
    public int Limit { get; set; } = ICodeTryLimit.Limit;

    /// <summary>The moment a refusal names.</summary>
    public DateTimeOffset RetryAt { get; set; } = new(2026, 12, 18, 11, 0, 0, TimeSpan.Zero);

    /// <summary>The places taken and not freed: the wrong codes counted, and the reservations of tries in progress.</summary>
    public IReadOnlyList<CodeTryReservation.Reserved> Taken => _taken;

    /// <summary>The places counted as wrong codes, in order.</summary>
    public List<CodeTryReservation.Reserved> Counted { get; } = [];

    /// <summary>How many reservations were asked for, refused ones included.</summary>
    public int Asked { get; private set; }

    public CodeTryReservation TryReserve(System.Net.IPAddress? client)
    {
        Asked++;
        if (_taken.Count >= Limit)
            return new CodeTryReservation.Refused(RetryAt);

        var reserved = new CodeTryReservation.Reserved(client ?? System.Net.IPAddress.IPv6Any);
        _taken.Add(reserved);
        return reserved;
    }

    public void Count(CodeTryReservation.Reserved reservation)
    {
        Assert.Contains(_taken, taken => ReferenceEquals(taken, reservation));
        Assert.DoesNotContain(Counted, counted => ReferenceEquals(counted, reservation));
        Counted.Add(reservation);
    }

    public void Free(CodeTryReservation.Reserved reservation)
    {
        Assert.DoesNotContain(Counted, counted => ReferenceEquals(counted, reservation));
        Assert.Equal(1, _taken.RemoveAll(taken => ReferenceEquals(taken, reservation)));
    }

    /// <summary>Takes every place but <paramref name="left"/>.</summary>
    public void Fill(int left = 0)
    {
        while (_taken.Count < Limit - left)
            Assert.IsType<CodeTryReservation.Reserved>(TryReserve(null));
    }
}

/// <summary>The client address port, a fixed address.</summary>
internal sealed class FakeClientAddress(System.Net.IPAddress? current) : IClientAddress
{
    public static readonly FakeClientAddress Peer = new(System.Net.IPAddress.Parse("203.0.113.7"));

    public System.Net.IPAddress? Current => current;
}
