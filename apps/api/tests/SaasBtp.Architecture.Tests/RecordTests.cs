using System.Text.RegularExpressions;
using Mono.Cecil;
using static SaasBtp.Architecture.Tests.Rules;

namespace SaasBtp.Architecture.Tests;

/// <summary>
/// The records ADR-ARCH-050 decision 3 keeps append-only are deleted by the retention alone (ADR-ARCH-050 decisions 4 and
/// 5, ADR-ARCH-081; #288, Done when 3). The database refuses an update of them, and the delete of one younger than 2
/// years or of a pending recovery's; what it cannot tell is which code deletes a record already past its 2 years. Two
/// checks hold that: no SQL text of the API's modules and hosts names one of the three tables in a delete, an update or a
/// truncate but the retention's three deletes, whatever its case and however its words are spread over lines; and no
/// method of those assemblies removes, updates or bulk-changes one of their record types through Entity Framework's
/// generic methods. SQL built by concatenating its words, and Entity Framework's untyped forms (<c>Remove(object)</c>,
/// an entry's state set to deleted), are not read: ADR-ARCH-081 decision 5 records that residual risk.
/// </summary>
public sealed partial class RecordTests
{
    /// <summary>The three record tables, as <c>StoreNames</c> names them.</summary>
    private static readonly string[] Tables = ["dispute_records", "assisted_requests", "assisted_recovery_records"];

    /// <summary>The record types mapped onto them.</summary>
    private static readonly string[] RecordTypes =
    [
        "SaasBtp.Identity.Adapters.Persistence.Disputes.DisputeRecord",
        "SaasBtp.Identity.Adapters.Persistence.Recoveries.AssistedRequestRecord",
        "SaasBtp.Identity.Adapters.Persistence.Recoveries.AssistedRecoveryRecord",
    ];

    /// <summary>The statements of the retention's source that may change them: one delete from each, once.</summary>
    private static readonly string[] RetentionStatements =
    [
        "delete from identity.assisted_recovery_records",
        "delete from identity.assisted_requests",
        "delete from identity.dispute_records",
    ];

    /// <summary>The Entity Framework methods that remove, update or bulk-change an entity.</summary>
    private static readonly string[] ChangingMethods =
    [
        "Remove", "RemoveRange", "Update", "UpdateRange", "ExecuteDelete", "ExecuteDeleteAsync", "ExecuteUpdate", "ExecuteUpdateAsync",
    ];

    /// <summary>
    /// Outside comments and tests, no source text of the API names one of the three tables after <c>delete from</c>,
    /// <c>update</c> or <c>truncate</c>, in any case and across lines, but the retention's three deletes, each once.
    /// </summary>
    [Fact]
    public void OnlyTheRetentionDeletesFromTheRecordTables()
    {
        var directory = Path.Combine(Solution.RepositoryRoot, "apps", "api", "src") + Path.DirectorySeparatorChar;
        var separator = Path.DirectorySeparatorChar;
        var breaches = new List<string>();
        var retention = new List<string>();
        foreach (var file in Solution.SourceFiles("*.cs").Where(file => file.StartsWith(directory, StringComparison.Ordinal)
            && !file.Contains($"{separator}tests{separator}", StringComparison.Ordinal)))
        {
            foreach (var statement in Changes(File.ReadAllText(file)))
            {
                if (Path.GetFileName(file) == "RecordRetention.cs")
                    retention.Add(statement);
                else
                    breaches.Add($"{Relative(file)} changes a record table outside the retention: {statement}");
            }
        }

        if (!retention.Order(StringComparer.Ordinal).SequenceEqual(RetentionStatements))
            breaches.Add($"the retention changes the record tables in [{string.Join(", ", retention)}], not once in each delete it may");
        Breaches.None(breaches);
    }

    public static TheoryData<string> Disguised => new()
    {
        "DELETE FROM identity.dispute_records WHERE id = @id",
        "delete\n    from identity.assisted_requests\n    where id = @id",
        "Delete From  Identity.Assisted_Recovery_Records",
        "update identity.dispute_records set reported = ''",
        "UPDATE\nidentity.assisted_requests SET former_contact_value = ''",
        "truncate table identity.assisted_recovery_records",
        "delete from only identity.dispute_records",
        "delete from \"identity\".\"dispute_records\"",
    };

    /// <summary>The scan reads a change of a record table whatever its case, its spacing and its quoting.</summary>
    [Theory]
    [MemberData(nameof(Disguised))]
    public void TheScanReadsAChangeWhateverItsCaseAndLines(string text) =>
        Assert.Single(Changes($"var sql = \"\"\"\n{text}\n\"\"\";"));

    /// <summary>A comment, a read, and another table are not changes of a record table.</summary>
    [Fact]
    public void TheScanReadsNoCommentReadOrOtherTable() =>
        Assert.Empty(Changes(
            """
            // delete from identity.dispute_records
            /// <summary>delete from identity.assisted_requests</summary>
            select * from identity.dispute_records;
            delete from identity.dispute_records_archive;
            delete from identity.notices;
            """));

    /// <summary>No method of the API's modules and hosts removes, updates or bulk-changes a record type through Entity Framework.</summary>
    [Fact]
    public void NoCodeChangesARecordThroughEntityFramework()
    {
        var breaches = ModuleAssemblies.Concat(HostAssemblies)
            .SelectMany(assembly => Il.Bodies(assembly.Location))
            .SelectMany(body => body.Calls
                .Where(call => ChangingMethods.Contains(call.Name, StringComparer.Ordinal) && NamesARecordType(call))
                .Select(call => $"{body.Location} calls {call.DeclaringType.FullName}::{call.Name}"))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Breaches.None(breaches);
    }

    /// <summary>The check above reports a call whose generic arguments name a record type.</summary>
    [Fact]
    public void TheCheckReadsARecordTypeInAGenericArgument()
    {
        var module = ModuleDefinition.CreateModule("Probe", ModuleKind.Dll);
        var record = new TypeReference("SaasBtp.Identity.Adapters.Persistence.Disputes", "DisputeRecord", module, module);
        var set = new GenericInstanceType(new TypeReference("Microsoft.EntityFrameworkCore", "DbSet`1", module, module)) { GenericArguments = { record } };
        var remove = new MethodReference("Remove", module.TypeSystem.Void, set);

        Assert.True(NamesARecordType(remove));
    }

    /// <summary>
    /// The changes of a record table <paramref name="source"/> holds, outside its comment lines, as
    /// <c>&lt;verb&gt; identity.&lt;table&gt;</c> in lower case: its comment lines dropped, its text read in any case, its
    /// words separated by any white space, line breaks included, its names quoted or not.
    /// </summary>
    internal static IReadOnlyList<string> Changes(string source)
    {
        var code = string.Join('\n', source.Split('\n').Where(line =>
        {
            var trimmed = line.TrimStart();
            return !trimmed.StartsWith("//", StringComparison.Ordinal) && !trimmed.StartsWith('*');
        }));
        return [.. Change().Matches(code)
            .Where(match => Tables.Contains(match.Groups["table"].Value.ToLowerInvariant(), StringComparer.Ordinal))
            .Select(match => $"{Verb(match.Groups["verb"].Value)} identity.{match.Groups["table"].Value.ToLowerInvariant()}")];
    }

    private static string Verb(string verb) => Regex.Replace(verb.ToLowerInvariant(), @"\s+", " ") switch
    {
        "truncate table" => "truncate",
        var other => other,
    };

    [GeneratedRegex(@"\b(?<verb>delete\s+from|update|truncate(?:\s+table)?)\s+(?:only\s+)?""?identity""?\s*\.\s*""?(?<table>[a-z_]+)""?(?![a-z_])", RegexOptions.IgnoreCase)]
    private static partial Regex Change();

    private static bool NamesARecordType(MethodReference call) =>
        Names(call.DeclaringType) || (call is GenericInstanceMethod generic && generic.GenericArguments.Any(Names));

    private static bool Names(TypeReference type) =>
        RecordTypes.Contains(type.FullName, StringComparer.Ordinal)
        || (type is GenericInstanceType generic && generic.GenericArguments.Any(Names));
}
