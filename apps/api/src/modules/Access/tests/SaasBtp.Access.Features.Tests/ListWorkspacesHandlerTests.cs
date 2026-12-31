using Microsoft.Extensions.Time.Testing;
using SaasBtp.Access.Domain.Permissions;
using SaasBtp.Access.Features.Ports;
using SaasBtp.Access.Features.Workspaces.List;

namespace SaasBtp.Access.Features.Tests;

/// <summary>
/// The listing of the workspaces with what the caller may do in each (contract.md BP-006 §2): permissions that cannot be read
/// lose no workspace, and hide neither an ended session nor a request that was given up.
/// </summary>
public sealed class ListWorkspacesHandlerTests
{
    private static readonly EnterableWorkspace First = Workspace("A");

    private static readonly EnterableWorkspace Second = Workspace("B");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EachWorkspaceHoldsItsOwnPermissionsAndAnEmptyListWhenThereIsNone()
    {
        var queries = new FakeAccessQueries
        {
            Workspaces = [First, Second],
            // One of a workspace that the listing did not return: entered between the two reads.
            Held = [new HeldPermission(Second.Id, "create_site"), new HeldPermission(Guid.NewGuid(), "create_site")],
        };

        var listing = await new ListWorkspacesHandler(queries, TimeProvider.System).HandleAsync(Token);

        Assert.Null(listing.PermissionsFailure);
        Assert.Equal([First, Second], listing.Workspaces.Select(listed => listed.Workspace));
        Assert.Equal([], listing.Workspaces[0].Permissions);
        Assert.Equal(["create_site"], listing.Workspaces[1].Permissions);
        Assert.Equal(PermissionList.All.Where(permission => PermissionList.LevelOf(permission) == PermissionLevel.Workspace), queries.Asked);
    }

    [Fact]
    public async Task PermissionsThatCannotBeReadLeaveTheWorkspacesWithoutThem()
    {
        var failure = new InvalidOperationException("unread");

        var listing = await new ListWorkspacesHandler(new FakeAccessQueries { Workspaces = [First, Second], PermissionsFailure = failure }, TimeProvider.System)
            .HandleAsync(Token);

        Assert.Same(failure, listing.PermissionsFailure);
        Assert.Equal([First, Second], listing.Workspaces.Select(listed => listed.Workspace));
        Assert.All(listing.Workspaces, listed => Assert.Null(listed.Permissions));
    }

    /// <summary>A read that ran out of time is a failure like another: nobody gave the request up.</summary>
    [Fact]
    public async Task APermissionReadCancelledByItselfLeavesTheWorkspacesWithoutThem()
    {
        var queries = new FakeAccessQueries { Workspaces = [First], PermissionsFailure = new OperationCanceledException() };

        Assert.Null(Assert.Single((await new ListWorkspacesHandler(queries, TimeProvider.System).HandleAsync(Token)).Workspaces).Permissions);
    }

    /// <summary>A read that hangs is given up in time for the workspaces to be answered.</summary>
    [Fact]
    public async Task APermissionReadThatHangsIsGivenUpAndLeavesTheWorkspacesWithoutThem()
    {
        var clock = new FakeTimeProvider();
        var listing = new ListWorkspacesHandler(new FakeAccessQueries { Workspaces = [First], PermissionsHang = true }, clock).HandleAsync(Token);

        clock.Advance(ListWorkspacesHandler.PermissionsWait - TimeSpan.FromMilliseconds(1));
        Assert.False(listing.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));

        var given = await listing.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Null(Assert.Single(given.Workspaces).Permissions);
        Assert.IsAssignableFrom<OperationCanceledException>(given.PermissionsFailure);
    }

    [Fact]
    public async Task ASessionThatEndedBetweenTheTwoReadsIsNotHidden() =>
        await Assert.ThrowsAsync<SessionEndedException>(() =>
            new ListWorkspacesHandler(new FakeAccessQueries { Workspaces = [First], PermissionsFailure = new SessionEndedException() }, TimeProvider.System).HandleAsync(Token));

    [Fact]
    public async Task ARequestGivenUpDuringThePermissionReadIsNotAnswered()
    {
        using var request = new CancellationTokenSource();
        var queries = new FakeAccessQueries
        {
            Workspaces = [First],
            PermissionsFailure = new OperationCanceledException(),
            OnPermissions = request.Cancel,
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => new ListWorkspacesHandler(queries, TimeProvider.System).HandleAsync(request.Token));
    }

    [Fact]
    public async Task WorkspacesThatCannotBeReadFailTheListing()
    {
        var queries = new FakeAccessQueries { WorkspacesFailure = new InvalidOperationException("unread") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ListWorkspacesHandler(queries, TimeProvider.System).HandleAsync(Token));
        Assert.Empty(queries.Asked);
    }

    private static EnterableWorkspace Workspace(string name) => new(Guid.CreateVersion7(), name, Guid.CreateVersion7(), DateTimeOffset.UnixEpoch);
}
