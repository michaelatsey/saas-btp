using System.Reflection;
using ArchUnitNET.xUnitV3;
using static SaasBtp.Architecture.Tests.Rules;

namespace SaasBtp.Architecture.Tests;

/// <summary>
/// A module's optional Pages project, <c>SaasBtp.&lt;Context&gt;.Pages</c> (ADR-ARCH-071, amending
/// ADR-ARCH-034 decisions 1 and 7): Razor components and their parameter types, public as Razor generates
/// them, which only the module's Adapters reference and render. Allowed to pass on an empty set: a module
/// without pages has no Pages project.
/// </summary>
public sealed class ModulePagesTests
{
    private static readonly string[] Suffixes = ["Domain", "Features", "Adapters", Solution.PagesSuffix];

    /// <summary>
    /// Rule 4: a module has its Domain, Features and Adapters projects, a Pages project being optional,
    /// and no other project outside its <c>tests/</c> folder.
    /// </summary>
    [Fact]
    public void AModuleHasItsThreeProjectsAndMayHaveAPagesProject()
    {
        var breaches = new List<string>();

        foreach (var module in Solution.Modules)
        {
            breaches.AddRange(new[] { module.Domain, module.Features, module.Adapters }
                .Where(layer => !File.Exists(layer.ProjectFile))
                .Select(layer => $"Module {module.Context} lacks its project {layer.Name}"));

            var allowed = Suffixes
                .Select(suffix => Path.Combine(module.Directory, $"SaasBtp.{module.Context}.{suffix}", $"SaasBtp.{module.Context}.{suffix}.csproj"))
                .ToHashSet(StringComparer.Ordinal);
            breaches.AddRange(module.ProjectFiles
                .Except(module.TestProjectFiles, StringComparer.Ordinal)
                .Where(project => !allowed.Contains(project))
                .Select(project => $"Module {module.Context} has {Relative(project)}, which is none of its Domain, Features, Adapters or Pages"));
        }

        Breaches.None(breaches);
    }

    /// <summary>
    /// Rule 1: the Pages project's types may be public, and they stay behind the module's surface:
    /// <c>ModuleSurfaceIsItsEntryPoint</c> still allows only <c>&lt;Context&gt;Module</c> in Adapters, and no
    /// public member of the entry point names a type of the Pages project, so that a host never needs one.
    /// </summary>
    [Fact]
    public void APagesProjectsTypesStayBehindTheEntryPoint()
    {
        var breaches = new List<string>();

        foreach (var module in Solution.Modules.Where(module => module.Pages is not null))
        {
            var pages = module.Pages!.Assembly;
            var entryPoint = module.Adapters.Assembly.GetType(module.EntryPointFullName);
            if (entryPoint is null)
            {
                breaches.Add($"{module.Adapters.Name} has no {module.EntryPointFullName}");
                continue;
            }

            breaches.AddRange(entryPoint
                .GetMembers(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .SelectMany(member => SignatureTypes(member).Select(type => (member, type)))
                .Where(use => use.type.Assembly == pages)
                .Select(use => $"{module.EntryPointFullName}.{use.member.Name} names {use.type.FullName}, of {module.Pages.Name}"));
        }

        Breaches.None(breaches);
    }

    /// <summary>
    /// Rule 2: a Pages project has no <c>ProjectReference</c> and no <c>PackageReference</c>, the ASP.NET
    /// Core shared framework being its only reference, and depends on no type of any module but its own.
    /// </summary>
    [Fact]
    public void APagesProjectReferencesNothingAndDependsOnNoModule()
    {
        var modules = Solution.Modules.Where(module => module.Pages is not null).ToList();
        var breaches = new List<string>();

        foreach (var module in modules)
        {
            var project = module.Pages!.ProjectFile;
            breaches.AddRange(ProjectFile.ProjectReferences(project).Select(reference => $"{module.Pages.Name} references {Relative(reference)}"));
            breaches.AddRange(ProjectFile.PackageReferences(project).Select(package => $"{module.Pages.Name} references the package {package}"));
            breaches.AddRange(ProjectFile.FrameworkReferences(project)
                .Where(framework => framework != AspNetCoreFramework)
                .Select(framework => $"{module.Pages.Name} references the framework {framework}"));
        }

        Breaches.None(breaches);

        if (modules.Count > 0)
        {
            TypesIn(modules.Select(module => module.Pages!.Assembly))
                .Should().FollowCustomCondition(
                    type => !DependencyTargets(type).Any(target =>
                        ModuleOf(target) is not null && AssemblyOf(target) != AssemblyOf(type)),
                    "depend on no type of any module",
                    "depends on a type of a module")
                .Check(Solution.Architecture);
        }
    }

    /// <summary>
    /// Rule 3: a Pages project is referenced by its own module's Adapters only: by no host, no other project
    /// of the module, its tests included, no other module and no other project of the repository.
    /// </summary>
    [Fact]
    public void APagesProjectIsReferencedByItsAdaptersOnly()
    {
        var owners = Solution.Modules
            .Where(module => module.Pages is not null)
            .ToDictionary(module => module.Pages!.ProjectFile, module => module.Adapters.ProjectFile, StringComparer.Ordinal);

        var breaches = Solution.SourceFiles("*.csproj")
            .Select(Path.GetFullPath)
            .SelectMany(project => ProjectFile.ProjectReferences(project)
                .Where(reference => owners.TryGetValue(reference, out var adapters) && adapters != project)
                .Select(reference => $"{Relative(project)} references {Relative(reference)}"))
            .ToList();

        Breaches.None(breaches);
    }

    private static IEnumerable<Type> SignatureTypes(MemberInfo member) => (member switch
    {
        MethodInfo method => [method.ReturnType, .. method.GetParameters().Select(parameter => parameter.ParameterType)],
        PropertyInfo property => [property.PropertyType],
        FieldInfo field => [field.FieldType],
        EventInfo { EventHandlerType: { } handler } => [handler],
        _ => Array.Empty<Type>(),
    }).SelectMany(Within);

    /// <summary>A type and the types it is made of: its element type and its generic arguments, read through.</summary>
    private static IEnumerable<Type> Within(Type type) =>
        [type, .. (type.HasElementType ? Within(type.GetElementType()!) : []), .. type.GenericTypeArguments.SelectMany(Within)];
}
