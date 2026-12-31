using SaasBtp.Access.Domain.Founding;
using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Permissions;
using SaasBtp.Access.Domain.Profiles;
using SaasBtp.Access.Domain.Workspaces;
using SaasBtp.Access.Features.Organizations.Found;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Features.Tests;

/// <summary>The caller port, set by the test.</summary>
internal sealed class FakeCaller(Caller? current) : ICaller
{
    public Caller? Current { get; } = current;

    /// <summary>A signed-in person who holds the confirmed-contact level.</summary>
    public static FakeCaller Confirmed() => new(new Caller(new UserId(Guid.NewGuid()), HasConfirmedContact: true));

    /// <summary>A signed-in person without the level.</summary>
    public static FakeCaller Unconfirmed() => new(new Caller(new UserId(Guid.NewGuid()), HasConfirmedContact: false));
}

/// <summary>
/// The founding port: it records every founding it is asked for and founds it in memory, so that
/// "nothing written" reads as "never called". A test can make it find the reference in use, say
/// which organization the caller currently owns, or fail.
/// </summary>
internal sealed class FakeFoundingStore : IFoundingStore
{
    private readonly List<(OrganizationId Reference, OrganizationName OrganizationName, WorkspaceName WorkspaceName, UserId Founder)> _calls = [];

    private readonly List<(OrganizationId Reference, UserId Owner)> _ownedReads = [];

    private readonly List<(OrganizationId Reference, OrganizationName OrganizationName, WorkspaceName WorkspaceName, UserId Founder)> _callsUnderTheirs = [];

    private readonly List<(OrganizationId Reference, OrganizationId Replacement, UserId Owner)> _nextGiven = [];

    public IReadOnlyList<(OrganizationId Reference, OrganizationName OrganizationName, WorkspaceName WorkspaceName, UserId Founder)> Calls => _calls;

    /// <summary>The current-ownership reads asked for, in order.</summary>
    public IReadOnlyList<(OrganizationId Reference, UserId Owner)> OwnedReads => _ownedReads;

    /// <summary>When true, a founding finds its reference already in use.</summary>
    public bool ReferenceInUse { get; init; }

    /// <summary>What the current-ownership read finds.</summary>
    public Organization? Owned { get; init; }

    /// <summary>When set, a founding throws it.</summary>
    public Exception? FoundingFailure { get; init; }

    /// <summary>When set, the current-ownership read throws it.</summary>
    public Exception? ReadFailure { get; init; }

    public Task<FoundingAttempt> FoundAsync(
        OrganizationId reference,
        OrganizationName organizationName,
        WorkspaceName workspaceName,
        UserId founder,
        CancellationToken cancellationToken = default)
    {
        _calls.Add((reference, organizationName, workspaceName, founder));
        if (FoundingFailure is not null)
        {
            return Task.FromException<FoundingAttempt>(FoundingFailure);
        }

        return Task.FromResult<FoundingAttempt>(ReferenceInUse
            ? new FoundingAttempt.ReferenceInUse()
            : new FoundingAttempt.Founded(CompanyFounding.Found(reference, organizationName, workspaceName, founder, founderProfile: null, TimeProvider.System)));
    }

    public Task<Organization?> FindOwnedAsync(OrganizationId reference, UserId owner, CancellationToken cancellationToken = default)
    {
        _ownedReads.Add((reference, owner));
        return ReadFailure is not null ? Task.FromException<Organization?>(ReadFailure) : Task.FromResult(Owned);
    }

    /// <summary>The foundings asked for under a reference that must be the founder's; <see cref="Calls"/> does not hold them.</summary>
    public IReadOnlyList<(OrganizationId Reference, OrganizationName OrganizationName, WorkspaceName WorkspaceName, UserId Founder)> CallsUnderTheirs => _callsUnderTheirs;

    /// <summary>The next references asked for, in order.</summary>
    public IReadOnlyList<(OrganizationId Reference, OrganizationId Replacement, UserId Owner)> NextGiven => _nextGiven;

    /// <summary>What a founding under a reference that must be the founder's comes to.</summary>
    public FoundingAttempt? AttemptUnderTheirs { get; init; }

    public Task<FoundingAttempt> FoundUnderTheirsAsync(
        OrganizationId reference,
        OrganizationName organizationName,
        WorkspaceName workspaceName,
        UserId founder,
        CancellationToken cancellationToken = default)
    {
        _callsUnderTheirs.Add((reference, organizationName, workspaceName, founder));
        return Task.FromResult(AttemptUnderTheirs ?? new FoundingAttempt.Founded(
            CompanyFounding.Found(reference, organizationName, workspaceName, founder, founderProfile: null, TimeProvider.System)));
    }

    public Task<Organization?> FindOwnedOrGiveNextAsync(
        OrganizationId reference, OrganizationId replacement, UserId owner, CancellationToken cancellationToken = default)
    {
        _nextGiven.Add((reference, replacement, owner));
        return ReadFailure is not null ? Task.FromException<Organization?>(ReadFailure) : Task.FromResult(Owned);
    }
}

/// <summary>The founding as a client that sends no <c>replacementId</c> asks for it.</summary>
internal static class FoundCompanyHandlerExtensions
{
    public static Task<FoundCompanyOutcome> HandleAsync(
        this FoundCompanyHandler handler, Guid reference, string? organizationName, string? workspaceName, CancellationToken cancellationToken) =>
        handler.HandleAsync(reference, organizationName, workspaceName, replacementId: null, cancellationToken);
}

/// <summary>The founding references' port: it records every call, and gives an account's first reference unless the test says otherwise.</summary>
internal sealed class FakeFoundingReferenceStore : IFoundingReferenceStore
{
    private readonly List<(OrganizationId Proposed, OrganizationId? Follows, UserId User)> _calls = [];

    public IReadOnlyList<(OrganizationId Proposed, OrganizationId? Follows, UserId User)> Calls => _calls;

    /// <summary>The references that are the person's, for <see cref="IsTheirsAsync"/>.</summary>
    public IReadOnlyList<Guid> Theirs { get; init; } = [];

    public Task<bool> IsTheirsAsync(OrganizationId reference, UserId user, CancellationToken cancellationToken = default) =>
        Task.FromResult(Theirs.Contains(reference.Value));

    /// <summary>What a call comes to, when it is not the proposal given at the first rank.</summary>
    public FoundingReferenceAttempt? Attempt { get; init; }

    public Task<FoundingReferenceAttempt> GiveAsync(
        OrganizationId proposed, OrganizationId? follows, UserId user, CancellationToken cancellationToken = default)
    {
        _calls.Add((proposed, follows, user));
        return Task.FromResult(Attempt ?? new FoundingReferenceAttempt.Given(
            OutstandingFounding.Give(user, [], [], proposed, follows: null, TimeProvider.System)!));
    }
}

/// <summary>The queries' port of the listing: what each of its two reads gives, or how it fails.</summary>
internal sealed class FakeAccessQueries : IAccessQueries
{
    private readonly List<PermissionKind> _asked = [];

    /// <summary>The workspaces the caller can enter.</summary>
    public IReadOnlyList<EnterableWorkspace> Workspaces { get; init; } = [];

    /// <summary>What the caller may do.</summary>
    public IReadOnlyList<HeldPermission> Held { get; init; } = [];

    /// <summary>When set, the read of the workspaces throws it.</summary>
    public Exception? WorkspacesFailure { get; init; }

    /// <summary>When set, the read of the permissions throws it.</summary>
    public Exception? PermissionsFailure { get; init; }

    /// <summary>Runs as the permissions are read.</summary>
    public Action OnPermissions { get; init; } = () => { };

    /// <summary>When true, the read of the permissions answers nothing until it is cancelled.</summary>
    public bool PermissionsHang { get; init; }

    /// <summary>The permissions asked.</summary>
    public IReadOnlyList<PermissionKind> Asked => _asked;

    public Task<IReadOnlyList<EnterableWorkspace>> ListEnterableWorkspacesAsync(CancellationToken cancellationToken = default) =>
        WorkspacesFailure is null ? Task.FromResult(Workspaces) : Task.FromException<IReadOnlyList<EnterableWorkspace>>(WorkspacesFailure);

    public async Task<IReadOnlyList<HeldPermission>> ListWorkspacePermissionsAsync(
        IReadOnlyList<PermissionKind> permissions, CancellationToken cancellationToken = default)
    {
        _asked.AddRange(permissions);
        OnPermissions();
        if (PermissionsHang)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        return PermissionsFailure is null ? Held : throw PermissionsFailure;
    }

    public Task<Organization?> FindVisibleOrganizationAsync(OrganizationId id, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The listing reads no organization.");
}
