using SaasBtp.Access.Domain.Permissions;

namespace SaasBtp.Access.Domain.Tests;

/// <summary>The closed set of permissions (ADR-ARCH-095 sections 1 and 2).</summary>
public sealed class PermissionTests
{
    [Fact]
    public void Adr095_TheListedPermissionsTheirTokensAndTheirLevels() =>
        Assert.Equal(
            [(PermissionKind.CreateSite, "create_site", PermissionLevel.Workspace)],
            PermissionList.All.Select(permission => (permission, PermissionList.TokenOf(permission), PermissionList.LevelOf(permission))));

    [Fact]
    public void Adr095_EveryPermissionIsListedOnceUnderItsOwnToken()
    {
        Assert.Equal(Enum.GetValues<PermissionKind>(), PermissionList.All);
        Assert.Equal(PermissionList.All.Count, PermissionList.All.Select(PermissionList.TokenOf).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Adr095_AnActThatIsNotListedHasNeitherTokenNorLevel()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PermissionList.TokenOf((PermissionKind)int.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => PermissionList.LevelOf((PermissionKind)int.MaxValue));
    }
}
