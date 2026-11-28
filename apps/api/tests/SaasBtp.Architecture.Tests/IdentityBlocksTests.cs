using System.Reflection;
using static SaasBtp.Architecture.Tests.Rules;

namespace SaasBtp.Architecture.Tests;

/// <summary>
/// Only the Identity set references OpenIddict or ASP.NET Core Identity (ADR-ARCH-042 decision 6,
/// ADR-ARCH-058 decisions 2 to 4): the Identity module, its tests included, the identity host and
/// the identity host's tests. Every other project of the repository is checked, the API host, the
/// other modules, the runner, the tests under <c>apps/api/tests/</c> and the libraries included.
/// </summary>
public sealed class IdentityBlocksTests
{
    /// <summary>The names of the two blocks (ADR-ARCH-058 decision 3).</summary>
    private static readonly string[] Blocks = ["OpenIddict", "Microsoft.AspNetCore.Identity", "Microsoft.Extensions.Identity"];

    private static readonly string[] PackageReferenceItems = ["PackageReference", "GlobalPackageReference"];

    private static readonly string[] MsBuildFilePatterns = ["*.csproj", "*.props", "*.targets"];

    /// <summary>
    /// Reads, outside the Identity set:
    /// <list type="bullet">
    /// <item>every <c>PackageReference</c> and <c>GlobalPackageReference</c> of every project,
    /// <c>.props</c> and <c>.targets</c> file, by its <c>Include</c> and its <c>Update</c>, conditions
    /// not evaluated; a package id compared case-insensitively, as NuGet compares it;</item>
    /// <item>every type the build output of every project references (<see cref="Il.TypeReferences"/>),
    /// by its full name and its assembly's name, compared ordinally. ASP.NET Core Identity's types ship
    /// in the <c>Microsoft.AspNetCore.App</c> shared framework, so a project with that framework uses
    /// them with no package: only its compiled references show it.</item>
    /// </list>
    /// The build output is read at <c>bin/&lt;Configuration&gt;/&lt;TargetFramework&gt;/&lt;project&gt;.dll</c>
    /// next to each project file, in this test assembly's configuration, the target framework being
    /// the project's own or the root <c>Directory.Build.props</c>'s. The rule therefore needs the whole
    /// solution built in that configuration first (<c>apps/api/CLAUDE.md</c>): a missing output is a
    /// breach, and an output older than its sources is read as it stands.
    /// </summary>
    [Fact]
    public void OnlyIdentityReferencesOpenIddictOrAspNetCoreIdentity()
    {
        var breaches = new List<string>();

        breaches.AddRange(MsBuildFilePatterns
            .SelectMany(Solution.SourceFiles)
            .Where(file => !InIdentitySet(file))
            .Order(StringComparer.Ordinal)
            .SelectMany(file => PackageReferenceItems
                .SelectMany(item => ProjectFile.Items(file, item)
                    .SelectMany(reference => reference.Include.Concat(reference.Update))
                    .Where(package => IsBlock(package, StringComparison.OrdinalIgnoreCase))
                    .Select(package => $"{Relative(file)} has a {item} to {package}"))));

        var configuration = typeof(IdentityBlocksTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var defaultFramework = ProjectFile.Property(Path.Combine(Solution.RepositoryRoot, "Directory.Build.props"), "TargetFramework");

        foreach (var project in Solution.SourceFiles("*.csproj").Where(file => !InIdentitySet(file)).Order(StringComparer.Ordinal))
        {
            var framework = ProjectFile.Property(project, "TargetFramework") ?? defaultFramework;
            var name = Path.GetFileNameWithoutExtension(project);
            var output = Path.Combine(Path.GetDirectoryName(project)!, "bin", configuration, framework ?? "", $"{name}.dll");
            if (framework is null || !File.Exists(output))
            {
                breaches.Add($"{Relative(project)} has no build output at {Relative(output)}: build the solution in {configuration} first");
                continue;
            }

            breaches.AddRange(Il.TypeReferences(output)
                .Where(type => IsBlock(type.FullName, StringComparison.Ordinal) || IsBlock(type.Assembly, StringComparison.Ordinal))
                .Select(type => $"{name} references {type.FullName} ({type.Assembly})")
                .Distinct(StringComparer.Ordinal));
        }

        Breaches.None(breaches);
    }

    [Theory]
    [InlineData("OpenIddict")]
    [InlineData("OpenIddict.AspNetCore")]
    [InlineData("OpenIddict.EntityFrameworkCore")]
    [InlineData("Microsoft.AspNetCore.Identity")]
    [InlineData("Microsoft.AspNetCore.Identity.EntityFrameworkCore")]
    [InlineData("Microsoft.AspNetCore.Identity.IdentityUser")]
    [InlineData("Microsoft.Extensions.Identity.Core")]
    [InlineData("Microsoft.Extensions.Identity.Stores")]
    public void TheBlocksAreMatched(string name)
    {
        Assert.True(IsBlock(name, StringComparison.Ordinal), $"{name} is not matched as OpenIddict or ASP.NET Core Identity.");
    }

    /// <summary>A package id is compared case-insensitively, as NuGet compares it; a type name is not.</summary>
    [Theory]
    [InlineData("openiddict.core")]
    [InlineData("MICROSOFT.ASPNETCORE.IDENTITY.ENTITYFRAMEWORKCORE")]
    public void APackageIdIsMatchedInAnyCase(string package)
    {
        Assert.True(IsBlock(package, StringComparison.OrdinalIgnoreCase), $"The package {package} is not matched.");
        Assert.False(IsBlock(package, StringComparison.Ordinal), $"The type name {package} is matched although its case differs.");
    }

    /// <summary>
    /// What the API host uses to validate tokens (ADR-ARCH-038, ADR-ARCH-043), and names that only
    /// look alike, are not the two blocks (ADR-ARCH-058 decision 3).
    /// </summary>
    [Theory]
    [InlineData("Microsoft.AspNetCore.Authentication.JwtBearer")]
    [InlineData("Microsoft.IdentityModel.Tokens")]
    [InlineData("Microsoft.IdentityModel.JsonWebTokens")]
    [InlineData("Microsoft.IdentityModel.Protocols.OpenIdConnect")]
    [InlineData("Microsoft.AspNetCore.IdentityModel")]
    [InlineData("OpenIddictLike")]
    [InlineData("System.Security.Principal.IIdentity")]
    [InlineData("SaasBtp.Identity.Adapters")]
    public void OtherNamesAreNotMatched(string name)
    {
        Assert.False(IsBlock(name, StringComparison.OrdinalIgnoreCase), $"{name} is matched as OpenIddict or ASP.NET Core Identity.");
    }

    /// <summary>Equal to a block's name, or that name followed by a dot (ADR-ARCH-058 decision 3).</summary>
    private static bool IsBlock(string name, StringComparison comparison) =>
        Blocks.Any(block => name.Equals(block, comparison) || name.StartsWith(block + ".", comparison));

    /// <summary>Under the Identity module, the identity host or the identity host's tests (ADR-ARCH-058 decision 2).</summary>
    private static bool InIdentitySet(string path)
    {
        var full = Path.GetFullPath(path);
        string[] roots =
        [
            Path.Combine(Solution.ModulesDirectory, IdentityContext),
            Path.Combine(Solution.RepositoryRoot, "apps", "api", "src", "hosts", IdentityHost),
            Path.Combine(Solution.RepositoryRoot, "apps", "api", "tests", $"{IdentityHost}.IntegrationTests"),
        ];
        return roots.Any(root => full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }
}
