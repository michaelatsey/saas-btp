using System.Text;
using SaasBtp.Identity.Adapters.Delivery;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Delivery;

/// <summary>
/// The callbacks' signatures against the providers' own worked examples (#265, ADR-ARCH-075), so that the host's
/// computation is checked against the providers' numbers and not only against the tests' reading of their steps.
/// </summary>
public sealed class CallbackSignatureTests
{
    /// <summary>
    /// Twilio's example (https://www.twilio.com/docs/usage/security, "Explore the algorithm yourself", dateModified
    /// 2026-10-14, read 2026-12-18): "Suppose your AuthToken is <c>12345</c>", the URL
    /// <c>https://example.com/myapp.php?foo=1&amp;bar=2</c>, its five POST parameters, given unsorted, and the
    /// signature <c>L/OH5YylLD5NRKLltdqwSvS0BnU=</c>.
    /// </summary>
    [Fact]
    public void TwilioSignatureIsTheOneTwilioDocuments()
    {
        KeyValuePair<string, string>[] form =
        [
            new("Digits", "1234"),
            new("To", "+18005551212"),
            new("From", "+14158675310"),
            new("Caller", "+14158675310"),
            new("CallSid", "CA1234567890ABCDE"),
        ];

        var signature = TwilioStatusCallback.Signature("12345", "https://example.com/myapp.php?foo=1&bar=2", form);

        Assert.Equal("L/OH5YylLD5NRKLltdqwSvS0BnU=", signature);
        Assert.True(TwilioStatusCallback.SignatureMatches(signature, "L/OH5YylLD5NRKLltdqwSvS0BnU="));
        Assert.False(TwilioStatusCallback.SignatureMatches(signature, "L/OH5YylLD5NRKLltdqwSvS0BnV="));
        Assert.False(TwilioStatusCallback.SignatureMatches(signature, ""));
    }

    /// <summary>
    /// Svix's example (https://docs.svix.com/receiving/verifying-payloads/how-manual, "Example signatures", read
    /// 2026-12-18), its secret's base64 part as the key: the message <c>msg_loFOjxBNrRLzqYUf</c> at
    /// <c>1731705121</c>, its payload, and the signature <c>v1,rAvfW3dJ/X/qxhsaXPOyyCGmRKsaKWcsNccKXlIktD0=</c>.
    /// </summary>
    [Fact]
    public void SvixSignatureIsTheOneSvixDocuments()
    {
        var key = Convert.FromBase64String("plJ3nmyCDGBKInavdOK15jsl");
        var body = Encoding.UTF8.GetBytes("""{"event_type":"ping","data":{"success":true}}""");

        var signature = ResendStatusCallback.Signature(key, "msg_loFOjxBNrRLzqYUf", "1731705121", body);

        Assert.Equal("rAvfW3dJ/X/qxhsaXPOyyCGmRKsaKWcsNccKXlIktD0=", signature);
        Assert.True(ResendStatusCallback.SignatureMatches(signature, "v1,rAvfW3dJ/X/qxhsaXPOyyCGmRKsaKWcsNccKXlIktD0="));
        Assert.True(ResendStatusCallback.SignatureMatches(signature, "v1,bm9ldHUjKzFob2VudXRob2VodWUzMjRvdWVvdW9ldQo= v1,rAvfW3dJ/X/qxhsaXPOyyCGmRKsaKWcsNccKXlIktD0="));
        Assert.False(ResendStatusCallback.SignatureMatches(signature, "rAvfW3dJ/X/qxhsaXPOyyCGmRKsaKWcsNccKXlIktD0="));
        Assert.False(ResendStatusCallback.SignatureMatches(signature, "v2,rAvfW3dJ/X/qxhsaXPOyyCGmRKsaKWcsNccKXlIktD0="));
    }
}
