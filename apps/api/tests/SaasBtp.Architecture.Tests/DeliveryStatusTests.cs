using System.Reflection;
using static SaasBtp.Architecture.Tests.Rules;

namespace SaasBtp.Architecture.Tests;

/// <summary>
/// The delivery statuses are recorded, never relied on (ADR-ARCH-045 decision 2; #265, Done when 2: "No code path
/// reads a delivery status to decide an answer of BP-002"). Two checks hold it: the dependencies read from the IL of
/// every module and host assembly, through ArchUnitNET, show that only the writer's own types reach the status's
/// record, its store and its port, that both declare no method but the insert, and that only the erasures reach the
/// type that deletes statuses, whose methods return a row count alone; and the Identity module's C# sources name the
/// table in no statement but that insert, those two deletes (ADR-ARCH-079 decision 3) and the console's read of a
/// disputed account's statuses, which shows them to the operator and decides no answer (ADR-ARCH-050 decision 2,
/// ADR-ARCH-081).
/// </summary>
public sealed class DeliveryStatusTests
{
    private const string Record = "SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses.DeliveryStatusRecord";

    private const string Store = "SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses.DeliveryStatusStore";

    private const string Port = "SaasBtp.Identity.Features.Ports.IDeliveryStatusStore";

    private const string Erasure = "SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses.DeliveryStatusErasure";

    private const string Table = "delivery_statuses";

    /// <summary>
    /// The types that may depend on the record, the store or the port: those three, the record's mapping, the table's
    /// name, the context that maps it, the module's entry point that registers the store, and the slice's handler,
    /// which records a status and reads none. A closure or state machine the compiler generates inside one of them
    /// belongs to it (<see cref="Rules.NameChain"/>).
    /// </summary>
    private static readonly string[] Writers =
    [
        Record,
        Store,
        Port,
        "SaasBtp.Identity.Adapters.Persistence.DeliveryStatuses.DeliveryStatusConfiguration",
        "SaasBtp.Identity.Adapters.Persistence.StoreNames",
        "SaasBtp.Identity.Adapters.Persistence.IdentityStoreDbContext",
        "SaasBtp.Identity.Adapters.IdentityModule",
        "SaasBtp.Identity.Features.DeliveryStatuses.Record.RecordDeliveryStatusHandler",
    ];

    /// <summary>The types that may depend on the erasure: itself, the notices' erasure, the scheduler's job and the module's entry point.</summary>
    private static readonly string[] Erasers =
    [
        Erasure,
        "SaasBtp.Identity.Adapters.Persistence.Notices.NoticeErasure",
        "SaasBtp.Identity.Adapters.Scheduling.DeliveryStatusErasureJob",
        "SaasBtp.Identity.Adapters.IdentityModule",
    ];

    /// <summary>The one line of the dispute store's source that may name the table: the console's read, once (ADR-ARCH-081).</summary>
    private const string DisputeReadLine = $"join identity.{Table} as status";

    /// <summary>The lines of the erasure's source that may name the table, each once: its two deletes and the pick of the second's batch.</summary>
    private static readonly string[] ErasureLines =
    [
        $"delete from identity.{Table} as status",
        $"delete from identity.{Table}",
        $"select status.id from identity.{Table} as status",
    ];

    [Fact]
    public void OnlyTheWriterDependsOnTheDeliveryStatusesRecordStoreOrPort()
    {
        var types = Solution.Architecture.Types.ToList();
        var breaches = new List<string>();
        foreach (var name in new[] { Record, Store, Port })
        {
            if (!types.Any(type => type.FullName == name))
                breaches.Add($"{name} is not in the module's assemblies");
        }

        breaches.AddRange(types
            .Where(type => !Writers.Contains(Outermost(type), StringComparer.Ordinal))
            .SelectMany(type => DependencyTargets(type)
                .Where(target => target.FullName is Record or Store or Port)
                .Select(target => $"{type.FullName} depends on {target.FullName}"))
            .Distinct(StringComparer.Ordinal));

        Breaches.None(breaches);
    }

    [Fact]
    public void OnlyTheErasuresDependOnTheStatusesErasureWhichReturnsRowCountsAlone()
    {
        var breaches = Solution.Architecture.Types
            .Where(type => !Erasers.Contains(Outermost(type), StringComparer.Ordinal))
            .Where(type => DependencyTargets(type).Any(target => target.FullName == Erasure))
            .Select(type => $"{type.FullName} depends on {Erasure}")
            .ToList();

        var erasure = Solution.Modules.SelectMany(module => module.Layers).Select(layer => layer.Assembly.GetType(Erasure)).SingleOrDefault(found => found is not null);
        if (erasure is null)
            breaches.Add($"{Erasure} is not in the module's assemblies");
        else
        {
            var methods = erasure
                .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName)
                .ToList();
            breaches.AddRange(methods
                .Where(method => method.Name is not ("EraseAsync" or "EraseOfNoticesAsync") || method.ReturnType != typeof(Task<int>))
                .Select(method => $"{Erasure} declares {method.ReturnType.Name} {method.Name}"));
            if (methods.Count != 2)
                breaches.Add($"{Erasure} declares {methods.Count} methods, not two");
        }

        Breaches.None(breaches);
    }

    [Fact]
    public void TheStoreAndItsPortDeclareNoMethodButTheInsert()
    {
        var breaches = new List<string>();
        foreach (var name in new[] { Store, Port })
        {
            var type = Solution.Modules.SelectMany(module => module.Layers).Select(layer => layer.Assembly.GetType(name)).SingleOrDefault(found => found is not null);
            if (type is null)
            {
                breaches.Add($"{name} is not in the module's assemblies");
                continue;
            }

            breaches.AddRange(type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName && method.Name != "RecordAsync")
                .Select(method => $"{name} declares {method.Name}"));
        }

        Breaches.None(breaches);
    }

    /// <summary>
    /// Outside comments, the API's sources, every module and host, the identity host's own SQL included, name the
    /// table only as <c>StoreNames</c> names it, in the store's one statement, an insert, in the erasure's two
    /// deletes, and in the console's read of a disputed account (ADR-ARCH-081): no other SQL text reads it. Test sources
    /// are not scanned.
    /// </summary>
    [Fact]
    public void NoStatementButTheStoresInsertAndTheErasuresDeletesNamesTheTable()
    {
        var directory = Path.Combine(Solution.RepositoryRoot, "apps", "api", "src") + Path.DirectorySeparatorChar;
        var separator = Path.DirectorySeparatorChar;
        var breaches = new List<string>();
        var inserts = 0;
        var reads = 0;
        var erasures = new List<string>();
        foreach (var file in Solution.SourceFiles("*.cs").Where(file => file.StartsWith(directory, StringComparison.Ordinal)
            && !file.Contains($"{separator}tests{separator}", StringComparison.Ordinal)))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var code = lines[i].TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith('*') || !code.Contains(Table, StringComparison.Ordinal))
                    continue;

                var place = $"{Relative(file)}:{i + 1}";
                switch (Path.GetFileName(file))
                {
                    case "StoreNames.cs" when code.Contains($"\"{Table}\"", StringComparison.Ordinal):
                        break;
                    case "DeliveryStatusStore.cs" when code.Contains($"insert into identity.{Table} ", StringComparison.Ordinal):
                        inserts++;
                        break;
                    case "DisputeStore.cs" when code.TrimEnd() == DisputeReadLine:
                        reads++;
                        break;
                    case "DeliveryStatusErasure.cs" when ErasureLines.Contains(code.TrimEnd(), StringComparer.Ordinal):
                        erasures.Add(code.TrimEnd());
                        break;
                    default:
                        breaches.Add($"{place} names {Table} outside the store's insert, the erasure's deletes and the console's read");
                        break;
                }
            }
        }

        if (inserts != 1)
            breaches.Add($"the store has {inserts} insert(s) into identity.{Table}, not one");
        if (reads != 1)
            breaches.Add($"the dispute store reads identity.{Table} in {reads} line(s), not one");
        if (!erasures.Order(StringComparer.Ordinal).SequenceEqual(ErasureLines.Order(StringComparer.Ordinal)))
            breaches.Add($"the erasure names identity.{Table} in {erasures.Count} line(s), not once in each of the {ErasureLines.Length} it may");
        Breaches.None(breaches);
    }

    /// <summary>The full name of the outermost type <paramref name="type"/> is nested in, or its own.</summary>
    private static string Outermost(ArchUnitNET.Domain.IType type)
    {
        var chain = NameChain(type).ToList();
        return type.Namespace.FullName.Length == 0 ? chain[0] : $"{type.Namespace.FullName}.{chain[0]}";
    }
}
