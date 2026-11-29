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
        var context = Context(OpenIddictServer.AuthorizationPath, unitOfWork, client);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new OpenIddictUnitOfWorkMiddleware(async request =>
        {
            await request.Response.Body.WriteAsync(Answer, TestContext.Current.CancellationToken);
            throw new InvalidOperationException("Downstream failure.");
        }).InvokeAsync(context));

        Assert.False(unitOfWork.Committed);
        Assert.Empty(client.ToArray());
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

    private static DefaultHttpContext Context(string path, ITransactionalUnitOfWork unitOfWork, Stream client)
    {
        var services = new ServiceCollection().AddSingleton(unitOfWork).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = path;
        context.Response.Body = client;
        return context;
    }

    /// <summary>A unit of work that runs the operation, then commits or fails to, and records it.</summary>
    private sealed class RecordingUnitOfWork : ITransactionalUnitOfWork
    {
        public bool FailCommit { get; init; }

        public bool Committed { get; private set; }

        public async Task ExecuteAsync<TState>(Func<TState, CancellationToken, Task> operation, TState state, CancellationToken ct = default)
        {
            await operation(state, ct);
            Commit();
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
