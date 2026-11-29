using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>The delivery port's fake, which the handlers' tests read (BP-002 contract.md section 9).</summary>
public sealed class FakeMessageDeliveryTests
{
    private static readonly Contact Address = new ContactReader(DestinationList.Create(["+225"]).Value, e => e?.ToUpperInvariant())
        .Read("awa@exemple.ci").Value;

    [Fact]
    public async Task ItRecordsWhatWasSentAndToWhomAndAnswersItsIdentifiersInOrder()
    {
        var delivery = new FakeMessageDelivery();
        Assert.True(SignInCode.TryParse("48151623", out var code));

        var first = await delivery.SendAsync(Bench.P1, Message.Code(code), TestContext.Current.CancellationToken);
        var second = await delivery.SendAsync(Address, Message.StopCode(code), TestContext.Current.CancellationToken);

        Assert.Equal("fake-1", first.Value.ProviderMessageId);
        Assert.Equal("fake-2", second.Value.ProviderMessageId);
        Assert.Equal([Bench.P1, Address], delivery.Sent.Select(sent => sent.To));
        Assert.Equal([MessageKind.Code, MessageKind.StopCode], delivery.Sent.Select(sent => sent.Message.Kind));
        Assert.Contains("48151623", delivery.Renderer.Sms(delivery.Sent[0].Message).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ItAnswersTheFailureATestSets()
    {
        var delivery = new FakeMessageDelivery { Failure = DeliveryErrors.Unavailable };
        Assert.True(SignInCode.TryParse("48151623", out var code));

        var result = await delivery.SendAsync(Bench.P1, Message.Code(code), TestContext.Current.CancellationToken);

        Assert.Equal(DeliveryErrors.Unavailable, result.Error);
        Assert.Single(delivery.Sent);
    }
}
