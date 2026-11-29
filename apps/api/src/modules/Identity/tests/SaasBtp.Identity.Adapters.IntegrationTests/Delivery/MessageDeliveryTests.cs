using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Features.Ports;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// The delivery port: a message reaches the adapter of its contact's kind (#264, Done when 1); an
/// SMS to a country off the destination list is refused before any request (ADR-ARCH-055 decision
/// 2); outside Production, a setting group left unset fails the sends that need it, with no request
/// and no exception (#264, Done when 2).
/// </summary>
public sealed class MessageDeliveryTests
{
    [Fact]
    public async Task APhoneNumberIsSentBySmsOnly()
    {
        await using var bench = await DeliveryBench.StartAsync();

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.True(result.IsSuccess);
        Assert.Single(bench.Stub.Sms);
        Assert.Empty(bench.Stub.Emails);
    }

    [Fact]
    public async Task AnAddressIsSentByEmailOnly()
    {
        await using var bench = await DeliveryBench.StartAsync();

        var result = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.True(result.IsSuccess);
        Assert.Single(bench.Stub.Emails);
        Assert.Empty(bench.Stub.Sms);
    }

    /// <summary>
    /// A number read with a wider list (here <c>+33</c>), or restored from storage after the list was
    /// narrowed, is refused when the list of the host does not hold its country.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_055_AnSmsToACountryOffTheDestinationListIsRefusedBeforeAnyRequest()
    {
        await using var bench = await DeliveryBench.StartAsync();

        var result = await bench.SendAsync(DeliveryBench.France, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.OffDestinationList, result.Error);
        Assert.Empty(bench.Stub.Requests);
    }

    [Fact]
    public async Task ADR_ARCH_055_AnSmsToACountryOnTheListIsSent()
    {
        await using var bench = await DeliveryBench.StartAsync(edit: settings => settings["Contacts:Destinations:1"] = "+33");

        var result = await bench.SendAsync(DeliveryBench.France, DeliveryBench.MessageOf("code"));

        Assert.True(result.IsSuccess);
        Assert.Equal("+33612345678", Assert.Single(bench.Stub.Sms).To);
    }

    /// <summary>Which contact of the two each unset group fails, the other still sent.</summary>
    public static readonly TheoryData<string, bool, bool> UnsetGroups = new()
    {
        { "Messages", false, false },
        { "Delivery:Twilio", false, true },
        { "Delivery:Resend", true, false },
        { "Contacts:Destinations", false, true },
    };

    [Theory]
    [MemberData(nameof(UnsetGroups))]
    public async Task OutsideProductionAnUnsetGroupFailsTheSendsThatNeedItWithNoRequest(string group, bool smsSent, bool emailSent)
    {
        await using var bench = await DeliveryBench.StartAsync(edit: settings =>
        {
            foreach (var key in DeliveryBench.Groups[group])
                settings.Remove(key);
        });

        var delivery = Record.Exception(() => bench.Services.GetRequiredService<IMessageDelivery>());
        var sms = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));
        var email = await bench.SendAsync(DeliveryBench.Address, DeliveryBench.MessageOf("code"));

        Assert.Null(delivery);
        Assert.Equal(smsSent, sms.IsSuccess);
        Assert.Equal(emailSent, email.IsSuccess);
        if (!smsSent)
            Assert.Equal(DeliveryErrors.NotConfigured, sms.Error);
        if (!emailSent)
            Assert.Equal(DeliveryErrors.NotConfigured, email.Error);
        Assert.Equal(smsSent ? 1 : 0, bench.Stub.Sms.Count);
        Assert.Equal(emailSent ? 1 : 0, bench.Stub.Emails.Count);
    }

    [Fact]
    public async Task AnInvalidDestinationListFailsAnSmsWithNoRequest()
    {
        await using var bench = await DeliveryBench.StartAsync(edit: settings => settings["Contacts:Destinations:0"] = "France");

        var result = await bench.SendAsync(DeliveryBench.Phone, DeliveryBench.MessageOf("code"));

        Assert.Equal(DeliveryErrors.NotConfigured, result.Error);
        Assert.Empty(bench.Stub.Requests);
    }

    [Fact]
    public async Task ASendNeedsAContactAndAMessage()
    {
        await using var bench = await DeliveryBench.StartAsync();
        var delivery = bench.Services.GetRequiredService<IMessageDelivery>();

        await Assert.ThrowsAsync<ArgumentNullException>(() => delivery.SendAsync(null!, DeliveryBench.MessageOf("code"), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() => delivery.SendAsync(DeliveryBench.Phone, null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TheDeliveryIsRegisteredOnceAndTransient()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddIdentityModule(DeliveryBench.Configuration(DeliveryBench.Settings(null)), "Production");

        var registration = Assert.Single(services, service => service.ServiceType == typeof(IMessageDelivery));
        Assert.Equal(ServiceLifetime.Transient, registration.Lifetime);
        Assert.Equal(ContactKind.Phone, DeliveryBench.Phone.Kind);
    }
}
