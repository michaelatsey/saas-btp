using SaasBtp.Access.Domain.Permissions;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Features.Workspaces.List;

/// <summary>
/// Lists the workspaces the caller can enter (contract.md BP-001 §2): those for which
/// <c>access.may_act_in</c> is true for the caller, as the queries port returns them, with no
/// condition of its own (ADR-ARCH-032 §5); and, for each, the acts they may do there (contract.md BP-006 §2). It lets a client
/// show where the caller may act and what they may do, and decides neither.
/// </summary>
internal sealed class ListWorkspacesHandler(IAccessQueries queries, TimeProvider clock)
{
    /// <summary>
    /// How long the permissions are waited for once the workspaces are read. The web application gives up on its reads after
    /// 5 s: a permission read that hangs must not cost it the workspaces.
    /// </summary>
    internal static readonly TimeSpan PermissionsWait = TimeSpan.FromSeconds(2);

    /// <summary>The permissions asked of a workspace.</summary>
    private static readonly IReadOnlyList<PermissionKind> Asked =
        [.. PermissionList.All.Where(permission => PermissionList.LevelOf(permission) == PermissionLevel.Workspace)];

    /// <summary>The workspaces the caller can enter, with what they may do in each when it can be read.</summary>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The workspaces, in the order the port returns them.</returns>
    /// <exception cref="SessionEndedException">The caller's session has ended, before either read.</exception>
    public async Task<WorkspaceListing> HandleAsync(CancellationToken cancellationToken = default)
    {
        var workspaces = await queries.ListEnterableWorkspacesAsync(cancellationToken).ConfigureAwait(false);
        if (workspaces.Count == 0)
        {
            return new WorkspaceListing([], PermissionsFailure: null);
        }

        IReadOnlyList<HeldPermission> held;
        using var expiry = new CancellationTokenSource(PermissionsWait, clock);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, expiry.Token);
        try
        {
            held = await queries.ListWorkspacePermissionsAsync(Asked, wait.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The workspaces were read: whatever keeps the permissions from being read, they are listed without them.
        catch (Exception failure) when (failure is not SessionEndedException && !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return new WorkspaceListing([.. workspaces.Select(workspace => new ListedWorkspace(workspace, Permissions: null))], failure);
        }

        var tokens = held.ToLookup(permission => permission.WorkspaceId, permission => permission.Token);
        return new WorkspaceListing(
            [.. workspaces.Select(workspace => new ListedWorkspace(workspace, [.. tokens[workspace.Id]]))],
            PermissionsFailure: null);
    }
}

/// <summary>The workspaces the caller can enter.</summary>
/// <param name="Workspaces">The workspaces.</param>
/// <param name="PermissionsFailure">What kept the permissions from being read, or <see langword="null"/>.</param>
internal sealed record WorkspaceListing(IReadOnlyList<ListedWorkspace> Workspaces, Exception? PermissionsFailure);

/// <summary>A workspace the caller can enter, and what they may do there.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Permissions">The tokens they hold there, or <see langword="null"/> when these could not be read.</param>
internal sealed record ListedWorkspace(EnterableWorkspace Workspace, IReadOnlyList<string>? Permissions);
