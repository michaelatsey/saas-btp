using System.Reflection;
using System.Runtime.CompilerServices;
using ArchUnitNET.xUnitV3;
using static SaasBtp.Architecture.Tests.Rules;

namespace SaasBtp.Architecture.Tests;

/// <summary>
/// The rules at a module's edge (ADR-ARCH-020, ADR-ARCH-034 §2, §4, §7): modules do not reach one
/// another, and a host reaches a module only through its entry point.
/// </summary>
public sealed class ModuleBoundaryTests
{
    private const string ServiceCollection = "Microsoft.Extensions.DependencyInjection.IServiceCollection";
    private const string Configuration = "Microsoft.Extensions.Configuration.IConfiguration";
    private const string EndpointRouteBuilder = "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder";

    /// <summary>
    /// With a single module there is no other module to reach: the type dependencies are read
    /// over the module's types, and none of them can target another module.
    /// </summary>
    [Fact]
    public void ModulesDoNotDependOnOneAnother()
    {
        TypesIn(ModuleAssemblies)
            .Should().FollowCustomCondition(
                type => !DependencyTargets(type).Any(target =>
                    ModuleOf(target) is { } other && other != ModuleOf(type)),
                "depend on no type of another module",
                "depends on a type of another module")
            .Check(Solution.Architecture);

        var references = Solution.Modules
            .SelectMany(module => module.ProjectFiles
                .SelectMany(project => ProjectFile.ProjectReferences(project)
                    .Where(reference => IsInModulesDirectory(reference) && !module.Contains(reference))
                    .Select(reference => $"{Relative(project)} references {Relative(reference)}")))
            .ToList();

        Breaches.None(references);
    }

    [Fact]
    public void HostsUseOnlyModuleEntryPoints()
    {
        TypesIn(HostAssemblies)
            .Should().FollowCustomCondition(
                type => !DependencyTargets(type).Any(target =>
                    ModuleOf(target) is { } module && target.FullName != module.EntryPointFullName),
                "use a module only through its <Context>Module",
                "uses a module type other than its <Context>Module")
            .Check(Solution.Architecture);

        // The same rule on the host's metadata: ArchUnitNET does not read Program.cs's top-level
        // statements (Il.TypeReferences).
        var used = Solution.Hosts
            .SelectMany(host => Il.TypeReferences(host.Assembly.Location)
                .Select(type => (host, type, module: Solution.Modules.FirstOrDefault(module => module.Layers.Any(layer => layer.Name == type.Assembly)))))
            .Where(use => use.module is not null && use.type.FullName != use.module.EntryPointFullName)
            .Select(use => $"{use.host.Name} uses {use.type.FullName}")
            .ToList();

        Breaches.None(used);

        var adapters = Solution.Modules.Select(module => module.Adapters.ProjectFile).ToHashSet(StringComparer.Ordinal);
        var references = Solution.Hosts
            .SelectMany(host => ProjectFile.ProjectReferences(host.ProjectFile)
                .Where(reference => IsInModulesDirectory(reference) && !adapters.Contains(reference))
                .Select(reference => $"{host.Name} references {Relative(reference)}"))
            .ToList();

        Breaches.None(references);
    }

    /// <summary>
    /// Every module but Identity: the Identity module is called by the identity host only, which
    /// partly supersedes ADR-ARCH-034 decision 2 for it (ADR-ARCH-058 decision 1).
    /// </summary>
    [Fact]
    public void ApiHostLoadsEveryModule()
    {
        var api = Assert.Single(Solution.Hosts, host => host.Name == ApiHost);

        var missing = Solution.Modules
            .Where(module => module.Context != IdentityContext)
            .SelectMany(module => MissingEntryPointCalls(api, module))
            .ToList();

        Breaches.None(missing);
    }

    /// <summary>
    /// No host but the identity host references the Identity module (ADR-ARCH-042 decision 1,
    /// ADR-ARCH-058 decision 1): the API host, and any other host, such as the health probe that
    /// ships in the API image. Neither through its project references, read transitively, which the
    /// compiler drops when no code uses them and which reach the module as well through the identity
    /// host's project, nor by a type its assembly references.
    /// </summary>
    [Fact]
    public void OnlyTheIdentityHostReferencesIdentity()
    {
        var identity = Assert.Single(Solution.Modules, module => module.Context == IdentityContext);
        var identityHost = Assert.Single(Solution.Hosts, host => host.Name == IdentityHost);
        var breaches = new List<string>();

        foreach (var host in Solution.Hosts.Where(host => host.Name != IdentityHost))
        {
            breaches.AddRange(ProjectClosure(host.ProjectFile)
                .Where(reached => identity.Contains(reached.Key) || reached.Key == identityHost.ProjectFile)
                .Select(reached => $"{host.Name} references {reached.Value}"));

            breaches.AddRange(Il.TypeReferences(host.Assembly.Location)
                .Where(type => identity.Layers.Any(layer => layer.Name == type.Assembly))
                .Select(type => $"{host.Name} uses {type.FullName}"));
        }

        Breaches.None(breaches);
    }

    /// <summary>
    /// The identity host references the Identity module's Adapters project, and, through its project
    /// references read transitively, no project of another module and no other host; it uses no type
    /// of another module, and calls both methods of <c>IdentityModule</c> (ADR-ARCH-058 decision 1).
    /// That it uses no Identity type other than <c>IdentityModule</c> is
    /// <see cref="HostsUseOnlyModuleEntryPoints"/>'s.
    /// </summary>
    [Fact]
    public void IdentityHostLoadsOnlyIdentity()
    {
        var host = Assert.Single(Solution.Hosts, candidate => candidate.Name == IdentityHost);
        var identity = Assert.Single(Solution.Modules, module => module.Context == IdentityContext);
        var references = ProjectFile.ProjectReferences(host.ProjectFile).ToList();
        var otherHosts = Solution.Hosts.Where(other => other != host).Select(other => other.ProjectFile).ToHashSet(StringComparer.Ordinal);

        var breaches = ProjectClosure(host.ProjectFile)
            .Where(reached => (IsInModulesDirectory(reached.Key) && !identity.Contains(reached.Key)) || otherHosts.Contains(reached.Key))
            .Select(reached => $"{host.Name} references {reached.Value}")
            .ToList();

        if (!references.Contains(identity.Adapters.ProjectFile))
        {
            breaches.Add($"{host.Name} does not reference {Relative(identity.Adapters.ProjectFile)}");
        }

        breaches.AddRange(Il.TypeReferences(host.Assembly.Location)
            .Select(type => (type, module: Solution.Modules.FirstOrDefault(module => module.Layers.Any(layer => layer.Name == type.Assembly))))
            .Where(use => use.module is not null && use.module.Context != IdentityContext)
            .Select(use => $"{host.Name} uses {use.type.FullName} of module {use.module!.Context}"));

        breaches.AddRange(MissingEntryPointCalls(host, identity));

        Breaches.None(breaches);
    }

    [Fact]
    public void ModuleSurfaceIsItsEntryPoint()
    {
        var breaches = new List<string>();

        foreach (var module in Solution.Modules)
        {
            var exported = module.Adapters.Assembly.GetExportedTypes();
            breaches.AddRange(exported
                .Where(type => type.FullName != module.EntryPointFullName)
                .Select(type => $"{type.FullName} is public in {module.Adapters.Name}"));

            var entryPoint = exported.SingleOrDefault(type => type.FullName == module.EntryPointFullName);
            if (entryPoint is null)
            {
                breaches.Add($"{module.Adapters.Name} has no public {module.EntryPointFullName}");
            }
            else
            {
                if (!(entryPoint.IsAbstract && entryPoint.IsSealed))
                {
                    breaches.Add($"{entryPoint.FullName} is not a static class");
                }

                if (!Offers(entryPoint, $"Add{module.Context}Module", ServiceCollection, Configuration))
                {
                    breaches.Add($"{entryPoint.FullName} offers no public static Add{module.Context}Module(IServiceCollection, IConfiguration)");
                }

                if (!Offers(entryPoint, $"Map{module.Context}Endpoints", EndpointRouteBuilder))
                {
                    breaches.Add($"{entryPoint.FullName} offers no public static Map{module.Context}Endpoints(IEndpointRouteBuilder)");
                }
            }

            // Allowed to pass on an empty set: on the skeleton of #214, Features holds no type yet.
            breaches.AddRange(module.Features.Assembly.GetExportedTypes()
                .Select(type => $"{type.FullName} is public in {module.Features.Name}"));
        }

        Breaches.None(breaches);
    }

    [Fact]
    public void InternalsVisibleToStaysInsideTheModule()
    {
        var breaches = new List<string>();

        foreach (var module in Solution.Modules)
        {
            string Test(string suffix) => $"SaasBtp.{module.Context}.{suffix}";
            var allowed = new Dictionary<Layer, string[]>
            {
                [module.Domain] = [],
                [module.Features] = [module.Adapters.Name, Test("Domain.Tests"), Test("Features.Tests"), Test("Adapters.IntegrationTests")],
                [module.Adapters] = [Test("Adapters.IntegrationTests")],
            };
            if (module.Pages is { } pages)
            {
                // ADR-ARCH-071: the Pages project's types are public; it grants nothing.
                allowed[pages] = [];
            }

            foreach (var (layer, friends) in allowed)
            {
                breaches.AddRange(layer.Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
                    .Select(attribute => attribute.AssemblyName.Split(',')[0].Trim())
                    .Where(friend => !friends.Contains(friend, StringComparer.Ordinal))
                    .Select(friend => $"{layer.Name} grants InternalsVisibleTo to {friend}"));
            }
        }

        Breaches.None(breaches);
    }

    /// <summary>
    /// Every project <paramref name="projectFile"/> reaches through its <c>ProjectReference</c> items,
    /// read transitively, keyed by full path, each with the chain that reaches it
    /// (<c>a.csproj -> b.csproj</c>). A reference that names no existing file ends the chain.
    /// </summary>
    private static Dictionary<string, string> ProjectClosure(string projectFile)
    {
        var reached = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Queue<(string Project, string Chain)>([(projectFile, Relative(projectFile))]);

        while (pending.Count > 0)
        {
            var (project, chain) = pending.Dequeue();
            if (!File.Exists(project))
            {
                continue;
            }

            foreach (var reference in ProjectFile.ProjectReferences(project))
            {
                if (reference != projectFile && reached.TryAdd(reference, $"{chain} -> {Relative(reference)}"))
                {
                    pending.Enqueue((reference, reached[reference]));
                }
            }
        }

        return reached;
    }

    /// <summary>
    /// The calls to <c>Add&lt;Context&gt;Module</c> and <c>Map&lt;Context&gt;Endpoints</c> of
    /// <paramref name="module"/> that the body of no method of <paramref name="host"/> makes.
    /// </summary>
    private static IEnumerable<string> MissingEntryPointCalls(Host host, Module module)
    {
        var calls = Il.Bodies(host.Assembly.Location).SelectMany(body => body.Calls).Select(Il.Definition).ToList();

        bool Calls(string method, params string[] parameters) => calls.Any(call =>
            call.DeclaringType.FullName == module.EntryPointFullName
            && call.Name == method
            && call.Parameters.Select(parameter => parameter.ParameterType.FullName).SequenceEqual(parameters));

        if (!Calls($"Add{module.Context}Module", ServiceCollection, Configuration))
        {
            yield return $"{host.Name} does not call {module.Context}Module.Add{module.Context}Module";
        }

        if (!Calls($"Map{module.Context}Endpoints", EndpointRouteBuilder))
        {
            yield return $"{host.Name} does not call {module.Context}Module.Map{module.Context}Endpoints";
        }
    }

    private static bool Offers(Type entryPoint, string name, params string[] parameters) =>
        entryPoint.GetMethods(PublicStatic).Any(method =>
            method.Name == name
            && method.GetParameters().Select(parameter => parameter.ParameterType.FullName).SequenceEqual(parameters));
}
