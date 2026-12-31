using System.Reflection;
using System.Runtime.CompilerServices;
using MicroKit.Domain.ValueObjects.Common;
using Microsoft.Extensions.Time.Testing;
using SaasBtp.Site.Domain.People;
using SaasBtp.Site.Domain.Sites;
using SaasBtp.Site.Domain.Workspaces;

namespace SaasBtp.Site.Domain.Tests;

/// <summary>The creation of a site, and what the domain never lets change (docs/domain/site.md).</summary>
public sealed class SiteTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 8, 15, 30, 250, TimeSpan.Zero);

    private static readonly SiteName Name = SiteName.Create("Résidence du Parc").Value;

    [Fact]
    public void INV_SITE_01_ASiteBelongsToTheWorkspaceItIsCreatedIn()
    {
        var workspace = new WorkspaceId(Guid.NewGuid());

        Assert.Equal(workspace, Create(workspace: workspace).WorkspaceId);
    }

    [Fact]
    public void INV_SITE_01_ASiteWithoutAWorkspaceIsRefused() =>
        Assert.Equal("workspaceId", Assert.Throws<ArgumentException>(() => Create(workspace: default(WorkspaceId))).ParamName);

    [Fact]
    public void INV_SITE_02_ASiteIsCreatedInProgressWhichCountsAsActive()
    {
        var site = Create();

        Assert.Equal(SiteState.InProgress, site.State);
        Assert.True(site.State.CountsAsActive());
    }

    [Fact]
    public void INV_SITE_02_AValueThatIsNoStateCountsAsNothing()
    {
        Assert.Equal([SiteState.InProgress], Enum.GetValues<SiteState>());
        Assert.Throws<ArgumentOutOfRangeException>(() => ((SiteState)1).CountsAsActive());
    }

    [Fact]
    public void INV_SITE_03_TheCreatorIsTheSubjectAndTheDateIsTheClocks()
    {
        var person = Guid.Parse("A1B2C3D4-0000-4000-8000-0000000000EF");

        var site = Create(creator: new UserId(person));

        // The canonical text, in lower case: what the policies of the database compare with the subject.
        Assert.Equal(new Actor("a1b2c3d4-0000-4000-8000-0000000000ef"), site.CreatedBy);
        Assert.Equal(Now, site.CreatedAt);
        Assert.Null(site.UpdatedAt);
        Assert.Null(site.UpdatedBy);
    }

    [Fact]
    public void INV_SITE_03_ASiteWithoutACreatorIsRefused() =>
        Assert.Equal("creator", Assert.Throws<ArgumentException>(() => Create(creator: default(UserId))).ParamName);

    /// <summary>No setter that other code can call, no operation, one way in: the workspace, the creator and the date stay.</summary>
    [Theory]
    [InlineData("INV-SITE-01")]
    [InlineData("INV-SITE-03")]
    public void INV_SITE_01_INV_SITE_03_NothingOfASiteCanBeChanged(string invariant)
    {
        const BindingFlags declared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var type = typeof(Domain.Sites.Site);

        Assert.All(
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance),
            property => Assert.False(property.SetMethod is { IsPrivate: false }, $"{invariant}: {property.Name} can be set."));
        Assert.Equal(
            [nameof(Domain.Sites.Site.Create)],
            type.GetMethods(declared)
                .Where(method => !method.IsSpecialName && !method.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                .Select(method => method.Name));
        Assert.All(type.GetConstructors(declared), constructor => Assert.True(constructor.IsPrivate));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("a1b2c3d4-0000-4000-8000-000000000000")]
    [InlineData("0199aaaa-bbbb-7ccc-cddd-eeee00000001")]
    public void AReferenceThatIsNotAUuidVersion7IsRefused(string reference) =>
        Assert.Equal("reference", Assert.Throws<ArgumentException>(() => Create(reference: new SiteId(Guid.Parse(reference)))).ParamName);

    [Fact]
    public void ASiteKeepsItsReferenceAndItsNameAndRaisesNoEvent()
    {
        var reference = new SiteId(Guid.CreateVersion7());

        var site = Create(reference: reference);

        Assert.Equal(reference, site.Id);
        Assert.Equal(Name, site.Name);
        Assert.Empty(site.DomainEvents);
    }

    private static Domain.Sites.Site Create(SiteId? reference = null, WorkspaceId? workspace = null, UserId? creator = null) =>
        Domain.Sites.Site.Create(
            reference ?? new SiteId(Guid.CreateVersion7()),
            workspace ?? new WorkspaceId(Guid.NewGuid()),
            Name,
            creator ?? new UserId(Guid.NewGuid()),
            new FakeTimeProvider(Now));
}
