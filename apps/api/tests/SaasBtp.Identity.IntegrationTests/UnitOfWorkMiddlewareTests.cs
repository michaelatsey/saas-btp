using Microsoft.AspNetCore.Diagnostics;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The unit of work around the authorization and token requests (the maintainer's F5 decision in
/// #271, condition 2): the answer reaches the client only once the transaction is committed; an
/// exception, or a commit that fails, sends nothing and rolls back. The middleware runs in process, on a
/// recording unit of work for the order, and on the Identity module's own unit of work for the rollback.
/// </summary>
public sealed class UnitOfWorkMiddlewareTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private static readonly byte[] Answer = Encoding.UTF8.GetBytes("error:invalid_request");

    [Fact]
    public async Task TheAnswerReachesTheClientOnlyAfterTheCommit()
    {
        var unitOfWork = new RecordingUnitOfWork();
        var client = new ClientStream(unitOfWork);
        var context = Context(OpenIddictServer.TokenPath, unitOfWork, client);

        await new OpenIddictUnitOfWorkMiddleware(request => request.Response.Body.WriteAsync(Answer, TestContext.Current.CancellationToken).AsTask()).InvokeAsync(context);

        Assert.True(unitOfWork.Committed);
        Assert.Equal(Answer, client.ToArray());
        Assert.False(client.WrittenBeforeCommit, "Bytes reached the client before the commit.");
    }

    [Fact]
    public async Task AnExceptionAfterTheAnswerIsWrittenSendsNothing()
    {
        var unitOfWork = new RecordingUnitOfWork();
        var client = new ClientStream(unitOfWork);
        var context = Context(OpenIddictServer.TokenPath, unitOfWork, client);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenIddictUnitOfWorkMiddleware(async request =>
        {
            await request.Response.Body.WriteAsync(Answer, TestContext.Current.CancellationToken);
            throw new InvalidOperationException("Downstream failure.");
        }).InvokeAsync(context));

        Assert.False(unitOfWork.Committed);
        Assert.Empty(client.ToArray());
    }

    /// <summary>
    /// #318: on the authorization endpoint, the sign-in pages, an exception after a redirect was prepared, or
    /// the commit's own, is answered here: nothing committed, the redirect cleared, 500 with no body.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnTheAuthorizationEndpointAFailureIsAnsweredFiveHundredWithNothingOfTheAnswer(bool commitFails)
    {
        var unitOfWork = new RecordingUnitOfWork { FailCommit = commitFails };
        var client = new ClientStream(unitOfWork);
        var context = Context(OpenIddictServer.AuthorizationPath, unitOfWork, client);

        await new OpenIddictUnitOfWorkMiddleware(async request =>
        {
            request.Response.StatusCode = StatusCodes.Status302Found;
            request.Response.Headers.Location = "https://field.example.test/sign-in/callback?code=x";
            await request.Response.Body.WriteAsync(Answer, TestContext.Current.CancellationToken);
            if (!commitFails)
                throw new InvalidOperationException("Downstream failure.");
        }).InvokeAsync(context);

        Assert.False(unitOfWork.Committed);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Empty(context.Response.Headers.Location.ToString());
        Assert.Empty(client.ToArray());
    }

    /// <summary>#318: on the authorization endpoint, an answer of 500 rolls the unit of work back; on the token endpoint it commits.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnTheAuthorizationEndpointAnAnswerOfFiveHundredCommitsNothing(bool authorization)
    {
        var unitOfWork = new RecordingUnitOfWork();
        var context = Context(authorization ? OpenIddictServer.AuthorizationPath : OpenIddictServer.TokenPath, unitOfWork, new MemoryStream());

        await new OpenIddictUnitOfWorkMiddleware(request =>
        {
            request.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Task.CompletedTask;
        }).InvokeAsync(context);

        Assert.Equal(!authorization, unitOfWork.Committed);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
    }

    [Fact]
    public async Task ACommitThatFailsSendsNothing()
    {
        var unitOfWork = new RecordingUnitOfWork { FailCommit = true };
        var client = new ClientStream(unitOfWork);
        var context = Context(OpenIddictServer.TokenPath, unitOfWork, client);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new OpenIddictUnitOfWorkMiddleware(request => request.Response.Body.WriteAsync(Answer, TestContext.Current.CancellationToken).AsTask()).InvokeAsync(context));

        Assert.Empty(client.ToArray());
    }

    /// <summary>
    /// ADR-ARCH-061 decision 8: once the unit of work has ended without committing, the registered exception
    /// handlers are given its exception, with a token the client's disconnection does not cancel, and the
    /// exception goes on, whatever they answer.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AUnitOfWorkThatDoesNotCommitIsGivenToTheExceptionHandlers(bool atCommit)
    {
        var unitOfWork = new RecordingUnitOfWork { FailCommit = atCommit };
        var handler = new RecordingExceptionHandler(unitOfWork);
        var context = Context(OpenIddictServer.TokenPath, unitOfWork, new MemoryStream(), handler);
        context.RequestAborted = new CancellationToken(canceled: true);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenIddictUnitOfWorkMiddleware(
            _ => atCommit ? Task.CompletedTask : throw new InvalidOperationException("Downstream failure.")).InvokeAsync(context));

        var (given, ended, cancelled) = Assert.Single(handler.Calls);
        Assert.Same(failure, given);
        Assert.True(ended, "The handler ran inside the unit of work.");
        Assert.False(cancelled);
    }

    /// <summary>A client gone once the unit of work has committed is no failure of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACommittedUnitOfWorkIsNotGivenToTheExceptionHandlers(bool clientGone)
    {
        var unitOfWork = new RecordingUnitOfWork();
        var handler = new RecordingExceptionHandler(unitOfWork);
        var context = Context(OpenIddictServer.TokenPath, unitOfWork, new MemoryStream(), handler);
        context.RequestAborted = new CancellationToken(clientGone);
        var middleware = new OpenIddictUnitOfWorkMiddleware(request => request.Response.Body.WriteAsync(Answer, TestContext.Current.CancellationToken).AsTask());

        if (clientGone)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => middleware.InvokeAsync(context));
        else
            await middleware.InvokeAsync(context);

        Assert.True(unitOfWork.Committed);
        Assert.Empty(handler.Calls);
    }

    /// <summary>On the module's own unit of work, a row written before an exception is rolled back.</summary>
    [Fact]
    public async Task AnExceptionRollsBackWhatTheRequestWrote()
    {
        var clientId = $"rolled-back-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityModule(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:SaasBtp"] = database.Migrated.Database.IdentityConnectionString })
            .Build());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Path = OpenIddictServer.TokenPath;
        context.Response.Body = new MemoryStream();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenIddictUnitOfWorkMiddleware(async request =>
        {
            var applications = request.RequestServices.GetRequiredService<IOpenIddictApplicationManager>();
            await applications.CreateAsync(new OpenIddictApplicationDescriptor { ClientId = clientId, ClientType = OpenIddictConstants.ClientTypes.Public }, TestContext.Current.CancellationToken);
            throw new InvalidOperationException("Downstream failure after a write.");
        }).InvokeAsync(context));

        // Thrown after CreateAsync returned: the row was written in the transaction before the failure.
        Assert.Equal("Downstream failure after a write.", failure.Message);

        await using var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand("select count(*) from identity.applications where client_id = @client_id", connection);
        count.Parameters.AddWithValue("client_id", clientId);
        Assert.Equal(0L, await count.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    private static DefaultHttpContext Context(string path, ITransactionalUnitOfWork unitOfWork, Stream client, IExceptionHandler? handler = null)
    {
        var services = new ServiceCollection().AddSingleton(unitOfWork).AddLogging();
        if (handler is not null)
            services.AddSingleton(handler);
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.Request.Path = path;
        context.Response.Body = client;
        return context;
    }

    /// <summary>A unit of work that runs the operation, then commits or fails to, and records it.</summary>
    private sealed class RecordingUnitOfWork : ITransactionalUnitOfWork
    {
        public bool FailCommit { get; init; }

        public bool Committed { get; private set; }

        /// <summary>Whether the operation and its commit, or its failure, are over.</summary>
        public bool Ended { get; private set; }

        public async Task ExecuteAsync<TState>(Func<TState, CancellationToken, Task> operation, TState state, CancellationToken ct = default)
        {
            try
            {
                await operation(state, ct);
                Commit();
            }
            finally
            {
                Ended = true;
            }
        }

        public async Task<TResult> ExecuteAsync<TState, TResult>(Func<TState, CancellationToken, Task<TResult>> operation, TState state, CancellationToken ct = default)
        {
            var result = await operation(state, ct);
            Commit();
            return result;
        }

        public ValueTask CommitAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public void DiscardChanges() => throw new NotSupportedException();

        private void Commit()
        {
            if (FailCommit)
            {
                throw new InvalidOperationException("The commit failed.");
            }

            Committed = true;
        }
    }

    /// <summary>Records each exception it is given, whether the unit of work was over, and whether its token was cancelled.</summary>
    private sealed class RecordingExceptionHandler(RecordingUnitOfWork unitOfWork) : IExceptionHandler
    {
        public List<(Exception Given, bool Ended, bool Cancelled)> Calls { get; } = [];

        public ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
        {
            Calls.Add((exception, unitOfWork.Ended, cancellationToken.IsCancellationRequested));
            return ValueTask.FromResult(true);
        }
    }

    /// <summary>The client's side of the response, recording whether a byte arrived before the commit.</summary>
    private sealed class ClientStream(RecordingUnitOfWork unitOfWork) : MemoryStream
    {
        public bool WrittenBeforeCommit { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Record();
            base.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Record();
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Record();
            return base.WriteAsync(buffer, cancellationToken);
        }

        private void Record() => WrittenBeforeCommit |= !unitOfWork.Committed;
    }
}
