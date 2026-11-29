using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Testing;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// No credential, code or stop secret in a log entry, nor a provider's identifier or error text, and
/// a contact written to a log masked as <see cref="MaskedContact"/> masks it (contract.md section 6;
/// #264, Done when 4). Every entry is read whole: its message, its values, its scopes, its exception.
/// </summary>
public sealed class DeliveryLogTests
{
    private const string LeakingId = "id-48151623-StopSecret0123456789-re_resend-key-secret-9Lm4-Awa.Kone@exemple.ci";

    public static readonly TheoryData<string, bool, bool> Sends = Cases();

    [Theory]
    [MemberData(nameof(Sends))]
    public async Task NoSecretAndOnlyTheMaskedContactIsLogged(string kind, bool byEmail, bool fails)
    {
        await using var bench = await DeliveryBench.StartAsync();
        if (fails)
        {
            bench.Stub.Answer(request => request.Path == "/emails"
                ? new StubAnswer(422, """{"name":"validation_error","message":"Awa.Kone@exemple.ci is invalid"}""")
                : new StubAnswer(400, """{"code":21211,"message":"The 'To' number +2250747318432 is not a valid phone number.","status":400}"""));
        }

        var to = byEmail ? DeliveryBench.Address : DeliveryBench.Phone;
        var result = await bench.SendAsync(to, DeliveryBench.MessageOf(kind));

        Assert.Equal(fails, result.IsFailure);
        var entries = DeliveryEntries(bench);
        Assert.NotEmpty(entries);
        AssertNothingLeaks(bench.Logs.Entries, to, result.IsSuccess ? result.Value.ProviderMessageId : null);
        Assert.Contains(entries, entry => entry.AllText.Contains(MaskedContact.Of(to).Value, StringComparison.Ordinal));
    }

    /// <summary>Resend's identifier is the provider's text, of no documented form: one holding every secret is returned, never logged.</summary>
    [Fact]
    public async Task AnEmailIdentifierHoldingSecretsIsReturnedButNotLogged()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(200, $$"""{"id":"{{LeakingId}}"}"""));

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("notice with the stop link"));

        Assert.Equal(LeakingId, result.Value.ProviderMessageId);
        AssertNothingLeaks(bench.Logs.Entries, DeliveryBench.Address, LeakingId);
    }

    /// <summary>Twilio's <c>sid</c> off its documented form is not accepted, and not logged either.</summary>
    [Fact]
    public async Task AnSmsIdentifierHoldingSecretsIsRefusedAndNotLogged()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(201, $$"""{"sid":"{{LeakingId}}"}"""));

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.True(result.IsFailure);
        AssertNothingLeaks(bench.Logs.Entries, DeliveryBench.Phone, LeakingId);
    }

    [Fact]
    public async Task AnAbortedRequestLogsNoSecret()
    {
        await using var bench = await DeliveryBench.StartAsync();
        bench.Stub.Answer(_ => new StubAnswer(0, Abort: true));

        await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("stop code"));

        Assert.NotEmpty(DeliveryEntries(bench));
        AssertNothingLeaks(bench.Logs.Entries, DeliveryBench.Phone, null);
    }

    [Fact]
    public async Task ARefusalBeforeAnyRequestLogsTheMaskedContact()
    {
        await using var bench = await DeliveryBench.StartAsync();

        await bench.SendAsync(DeliveryBench.France, DeliveryBench.MessageOf("code"));

        var entry = Assert.Single(DeliveryEntries(bench));
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("+33 ****5678", entry.AllText, StringComparison.Ordinal);
        AssertNothingLeaks(bench.Logs.Entries, DeliveryBench.France, null);
    }

    private static TheoryData<string, bool, bool> Cases()
    {
        var cases = new TheoryData<string, bool, bool>();
        foreach (var kind in DeliveryBench.KindNames)
        {
            foreach (var byEmail in new[] { false, true })
            {
                cases.Add(kind, byEmail, false);
                cases.Add(kind, byEmail, true);
            }
        }

        return cases;
    }

    private static List<LogEntry> DeliveryEntries(DeliveryBench bench) =>
        [.. bench.Logs.Entries.Where(entry => entry.Category.StartsWith("SaasBtp.Identity.Adapters.Delivery", StringComparison.Ordinal))];

    private static void AssertNothingLeaks(IReadOnlyList<LogEntry> entries, Contact to, string? providerId)
    {
        string[] secrets =
        [
            DeliveryBench.CodeDigits,
            DeliveryBench.StopSecret,
            DeliveryBench.ApiKeySecret,
            DeliveryBench.ResendKey,
            to.Value,
            to.NormalizedValue,
            DeliveryBench.Phone.Value,
            DeliveryBench.Address.Value,
            DeliveryBench.Address.NormalizedValue,
        ];

        foreach (var entry in entries)
        {
            foreach (var secret in secrets)
                Assert.DoesNotContain(secret, entry.AllText, StringComparison.OrdinalIgnoreCase);

            if (providerId is not null)
                Assert.DoesNotContain(providerId, entry.AllText, StringComparison.Ordinal);
        }
    }
}
