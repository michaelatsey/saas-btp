using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SaasBtp.Identity.Features.SignIn.RequestCode;

namespace SaasBtp.Identity.Features.Tests;

/// <summary>
/// The exception boundary of <c>POST /api/v1/sign-in/codes</c> (#395; the fourth stop's F5 on #270: "a
/// test injects a failing store"), its delegate called with fake ports, no host, database or network: any
/// failure is answered 500 with no body and one Error line naming its class and no value; a cancellation
/// of the client is rethrown only while the request's own phase runs; the handler is resolved inside the
/// boundary.
/// </summary>
public sealed class RequestSignInCodeEndpointTests
{
    [Theory]
    [InlineData("accept")]
    [InlineData("record")]
    public async Task AStoreThatThrowsBeforeTheCodeIsRecordedIs500WithNoBodyAndNothingSent(string member)
    {
        var bench = new SignInCodeBench();
        bench.Store.ThrowsFrom = member;
        using var lifetime = new FakeLifetime();

        var context = await CallAsync(bench, lifetime);

        AssertEmpty500(context, bench, nameof(InvalidOperationException));
        Assert.Empty(bench.Delivery.Sent);
    }

    [Fact]
    public async Task AWithdrawalThatThrowsIs500WithNoBody()
    {
        var bench = new SignInCodeBench();
        bench.Delivery.Failure = Ports.DeliveryErrors.Refused;
        bench.Store.ThrowsFrom = "withdraw";
        using var lifetime = new FakeLifetime();

        var context = await CallAsync(bench, lifetime);

        AssertEmpty500(context, bench, nameof(InvalidOperationException));
    }

    [Fact]
    public async Task ASendThatThrowsIs500WithNoBodyAndWithdrawsNothing()
    {
        var bench = new SignInCodeBench();
        bench.Delivery.Throws = new HttpRequestException("socket");
        using var lifetime = new FakeLifetime();

        var context = await CallAsync(bench, lifetime);

        AssertEmpty500(context, bench, nameof(HttpRequestException));
        Assert.Empty(bench.Store.Withdrawn);
    }

    [Fact]
    public async Task AClientCancellationWhileTheTokenIsCheckedIsRethrown()
    {
        var bench = new SignInCodeBench();
        using var aborted = new CancellationTokenSource();
        bench.Turnstile.Starting = aborted.Cancel;
        using var lifetime = new FakeLifetime();

        await Assert.ThrowsAsync<OperationCanceledException>(() => CallAsync(bench, lifetime, aborted));
        Assert.DoesNotContain(bench.Logs.Lines, line => line.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AClientCancellationWhileTheTokenIsAcceptedIsRethrown()
    {
        var bench = new SignInCodeBench();
        using var aborted = new CancellationTokenSource();
        bench.Store.Starting = call =>
        {
            if (call == "accept")
                aborted.Cancel();
        };
        using var lifetime = new FakeLifetime();

        await Assert.ThrowsAsync<OperationCanceledException>(() => CallAsync(bench, lifetime, aborted));
        Assert.DoesNotContain(bench.Logs.Lines, line => line.Level == LogLevel.Error);
    }

    /// <summary>
    /// Once the host's phase has started, a cancellation is a failure as any other, the client gone or not
    /// (attempt 5 F3 of #270's plan review): the host is stopping, and the 500 is answered if it still can.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHostCancellationWhileTheCodeIsRecordedIs500(bool clientGoneToo)
    {
        var bench = new SignInCodeBench();
        using var lifetime = new FakeLifetime();
        lifetime.StopApplication();
        using var aborted = new CancellationTokenSource();

        // The client goes away once the host's phase has started, as the code is recorded.
        bench.Store.Starting = call =>
        {
            if (clientGoneToo && call == "record")
                aborted.Cancel();
        };
        bench.Store.ThrowsFrom = "record";
        bench.Store.Failure = new OperationCanceledException(lifetime.ApplicationStopped);

        var context = await CallAsync(bench, lifetime, aborted);

        AssertEmpty500(context, bench, nameof(OperationCanceledException));
    }

    /// <summary>
    /// A client that drops while its body is read: Kestrel throws an <see cref="IOException"/> with the
    /// request aborted. It is the client's cancellation, rethrown, never a failure logged at Error
    /// (/code-review of #395, finding 4).
    /// </summary>
    [Fact]
    public async Task AClientGoneWhileTheBodyIsReadIsRethrownAndNotLoggedAsAFailure()
    {
        var bench = new SignInCodeBench();
        using var aborted = new CancellationTokenSource();
        using var lifetime = new FakeLifetime();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CallAsync(bench, lifetime, aborted, body: new AbortingBody(aborted)));

        Assert.DoesNotContain(bench.Logs.Lines, line => line.Level == LogLevel.Error);
        Assert.Empty(bench.Calls);
    }

    [Fact]
    public async Task AHostWithoutTheHandlerIs500WithNoBody()
    {
        var bench = new SignInCodeBench();
        using var lifetime = new FakeLifetime();

        var context = await CallAsync(bench, lifetime, registerHandler: false);

        AssertEmpty500(context, bench, nameof(InvalidOperationException));
    }

    [Fact]
    public async Task ABodyThatIsNotJsonIs400WithNoBody()
    {
        var bench = new SignInCodeBench();
        using var lifetime = new FakeLifetime();

        var context = await CallAsync(bench, lifetime, body: Body("contact=+225"), contentType: "application/x-www-form-urlencoded");

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
        Assert.Empty(bench.Calls);
    }

    private static void AssertEmpty500(HttpContext context, SignInCodeBench bench, string @class)
    {
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
        Assert.Null(context.Response.ContentType);
        var error = Assert.Single(bench.Logs.Lines, line => line.Level == LogLevel.Error);
        Assert.Contains(@class, error.Message, StringComparison.Ordinal);
        foreach (var value in new[] { SignInCodeBench.Phone, SignInCodeBench.Token, FakeSignInCodeStore.Code.Value })
        {
            Assert.All(bench.Logs.Lines, line => Assert.DoesNotContain(value, line.Message, StringComparison.Ordinal));
        }
    }

    private static async Task<HttpContext> CallAsync(
        SignInCodeBench bench,
        FakeLifetime lifetime,
        CancellationTokenSource? client = null,
        bool registerHandler = true,
        Stream? body = null,
        string contentType = "application/json")
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(bench.Logs);
        services.AddSingleton<IHostApplicationLifetime>(lifetime);
        services.AddOptions();
        if (registerHandler)
            services.AddSingleton(bench.Handler);

        var context = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            RequestAborted = client?.Token ?? TestContext.Current.CancellationToken,
        };
        context.Request.Method = "POST";
        context.Request.ContentType = contentType;
        context.Request.Body = body ?? Body($$"""{"contact":"{{SignInCodeBench.Phone}}","turnstileToken":"{{SignInCodeBench.Token}}"}""");
        context.Response.Body = new MemoryStream();

        var result = await RequestSignInCodeEndpoint.RequestAsync(context);
        await result.ExecuteAsync(context);
        return context;
    }

    private static MemoryStream Body(string text) => new(Encoding.UTF8.GetBytes(text));

    /// <summary>A body whose read aborts the request, then throws as Kestrel does for a dropped connection.</summary>
    private sealed class AbortingBody(CancellationTokenSource aborted) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw Abort();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw Abort();

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => throw Abort();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private IOException Abort()
        {
            aborted.Cancel();
            return new IOException("The client reset the request stream.");
        }
    }
}
