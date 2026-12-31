using SaasBtp.Testing;

namespace SaasBtp.Migrations.IntegrationTests;

public sealed class EmptyDatabaseRunTests(EmptyDatabaseRun run) : IClassFixture<EmptyDatabaseRun>
{
    [Fact]
    public void TheFirstRunSucceeds()
    {
        Assert.True(run.FirstRun.ExitCode == 0, run.FirstRun.Output);
    }

    [Fact]
    public void TheFirstRunCreatesTheJournalInTheDbupSchema()
    {
        Assert.Contains(EmptyDatabaseRun.JournalTable, run.JournalSchemaAfterFirstRun);
    }

    [Fact]
    public void TheFirstRunJournalsEveryScriptTheRunnerCarriesExceptTheAuthCoupledOnes()
    {
        var expected = EmptyDatabaseRun.EmbeddedScripts
            .Where(script => !AuthCoupledScripts.FileNames.Any(name => script.EndsWith("." + name, StringComparison.Ordinal)))
            .ToList();

        Assert.NotEmpty(expected);
        Assert.Equal(EmptyDatabaseRun.EmbeddedScripts.Count - AuthCoupledScripts.FileNames.Count, expected.Count);
        Assert.Equal(expected, run.JournaledScriptsAfterFirstRun);
        Assert.Equal(expected.Count, run.JournalEntriesAfterFirstRun);
    }

    [Fact]
    public void TheFirstRunNamesEachScriptItExcludes()
    {
        Assert.NotEmpty(AuthCoupledScripts.FileNames);
        Assert.All(
            AuthCoupledScripts.FileNames,
            name => Assert.Contains($"Excluded, not applied: {name}", run.FirstRun.Output, StringComparison.Ordinal));
    }

    [Fact]
    public void TheFirstRunCreatesTheAccessTablesAndFunctions()
    {
        string[] tables = ["founding_references", "memberships", "organizations", "ownerships", "profiles", "role_permissions", "roles", "workspace_accesses", "workspaces"];

        Assert.All(tables, table => Assert.Contains($"relation:{table}", run.AccessSchemaAfterFirstRun));
        Assert.Equal(
            [
                "function:account_has_profile", "function:current_profile_id", "function:hold_rights",
                "function:may_act_in", "function:may_in_workspace", "function:rights_key",
            ],
            run.AccessSchemaAfterFirstRun.Where(name => name.StartsWith("function:", StringComparison.Ordinal)));
    }

    /// <summary>
    /// The Identity module's store tables, the session function the API reads (ADR-ARCH-053
    /// decisions 2 and 5), and the trigger function that keeps an assisted recovery's record whole
    /// (ADR-ARCH-081 decision 6), in schema identity.
    /// </summary>
    [Fact]
    public void TheFirstRunCreatesTheIdentityTablesAndFunction()
    {
        string[] tables =
        [
            "account_claims", "account_logins", "account_passkeys", "account_tokens", "accounts",
            "applications", "authorizations", "contacts", "dispute_records", "scopes", "tokens", "turnstile_tokens",
        ];

        Assert.All(tables, table => Assert.Contains($"relation:{table}", run.IdentitySchemaAfterFirstRun));
        Assert.Equal(
            ["function:assisted_recovery_record_kept_whole", "function:session_is_active"],
            run.IdentitySchemaAfterFirstRun.Where(name => name.StartsWith("function:", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheRunsCreateNothingInThePublicSchema()
    {
        Assert.Equal(run.PublicBefore, run.PublicAfter);
        Assert.DoesNotContain(run.PublicAfter, name => name.StartsWith("relation:", StringComparison.Ordinal));
    }

    [Fact]
    public void ASecondRunSucceedsAndAppliesNothing()
    {
        Assert.True(run.SecondRun.ExitCode == 0, run.SecondRun.Output);
        Assert.Equal(run.JournalSchemaAfterFirstRun, run.JournalSchemaAfterSecondRun);
        Assert.Equal(run.JournalEntriesAfterFirstRun, run.JournalEntriesAfterSecondRun);
        Assert.Contains("No new scripts need to be executed", run.SecondRun.Output, StringComparison.Ordinal);
    }
}
