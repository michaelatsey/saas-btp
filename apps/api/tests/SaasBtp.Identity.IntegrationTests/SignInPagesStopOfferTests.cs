namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The offer to stop a suspending recovery on the sign-in pages (#331, contract.md §3.1 "Stop at sign-in", §7): its
/// answers when the recovery is no longer there to stop, and the ticket that carries the code to it.
/// </summary>
public sealed partial class SignInPagesTests
{
    /// <summary>contract.md §7, « Récupération déjà effectuée », as the sign-in pages show it, with no date.</summary>
    private const string TookEffect =
        "Cette récupération a déjà pris effet. Si vous ne la reconnaissez pas, contactez l'opérateur au +2252722204000 ou à operateur@saasbtp.ci pour la contester. Si vous n'avez plus aucun contact de ce compte, demandez-lui une récupération assistée.";

    /// <summary>
    /// ADR-ARCH-049 decision 6 on the pages: the recovery that suspended P1 took effect between the offer and
    /// « Arrêter la récupération »: the page says « Récupération déjà effectuée », nobody is signed in, the code not used.
    /// </summary>
    [Fact]
    public async Task AStopAfterTheRecoveryTookEffectShowsRecuperationDejaEffectuee()
    {
        await using var run = await RunAsync(day: 6, month: 3);
        var (p1, e1) = (NewPhone(), Run.NewEmail());
        var account = await run.SeedAsync(e1, p1);
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(run, await run.IdentityTokenAsync(e1), HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { p1 } }));
        run.Clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromMinutes(2));
        var code = await run.RequestCodeAsync(p1);
        var suspended = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        Assert.Contains(ContactSuspended, suspended.Text, StringComparison.Ordinal);
        run.Clock.Advance(TimeSpan.FromMinutes(3));
        await SchedulerRuns.RunOnceAsync(run.Identity, run.Superuser, run.Clock.Now);
        Assert.Equal(["took_effect"], await run.ReadAsync($"select outcome from identity.recoveries where account_id = '{account}'"));
        var authorizations = await run.CountAsync("select count(*) from identity.authorizations");

        var refused = await run.Browser.PostAsync(suspended.Fields("stop"));

        Assert.Equal((HttpStatusCode.OK, null), (refused.Status, refused.Location));
        Assert.Contains("<title>Récupération déjà effectuée</title>", refused.Text, StringComparison.Ordinal);
        Assert.Contains(TookEffect, refused.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(">Arrêter la récupération</button>", refused.Text, StringComparison.Ordinal);
        Assert.Equal(["false|0"], await run.ChallengeAsync(p1));
        Assert.Equal(authorizations, await run.CountAsync("select count(*) from identity.authorizations"));
    }

    /// <summary>
    /// contract.md §3.1, the second 409 on the pages: the recovery that suspended P1 was cancelled by the session that asked
    /// it, so « Arrêter la récupération » finds nothing to stop: the contact step holding P1 with « Il n'y a rien à
    /// arrêter. », the code not used.
    /// </summary>
    [Fact]
    public async Task AStopWithNoRecoveryLeftShowsTheContactStepWithNothingToStop()
    {
        await using var run = await RunAsync(day: 7, month: 3);
        var (p1, e1) = (NewPhone(), Run.NewEmail());
        var account = await run.SeedAsync(e1, p1);
        var awa = await run.IdentityTokenAsync(e1);
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(run, awa, HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { p1 } }));
        var code = await run.RequestCodeAsync(p1);
        var suspended = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        Assert.Contains(ContactSuspended, suspended.Text, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(run, awa, HttpMethod.Delete, PersonRequests.PendingRecovery, null));

        var refused = await run.Browser.PostAsync(suspended.Fields("stop"));

        Assert.Equal((HttpStatusCode.OK, null), (refused.Status, refused.Location));
        Assert.Contains(NothingToStop, refused.Text, StringComparison.Ordinal);
        Assert.Contains($"value=\"{p1}\"", refused.Text, StringComparison.Ordinal);
        Assert.Contains("data-action=\"sign_in_code\"", refused.Body, StringComparison.Ordinal);
        Assert.Equal(["false|0"], await run.ChallengeAsync(p1));
        Assert.Equal(["cancelled"], await run.ReadAsync($"select outcome from identity.recoveries where account_id = '{account}'"));
    }

    /// <summary>
    /// The offer's ticket is the pages' own: one altered, missing, or made for another flow (a creation question's, in
    /// another browser) is « no longer valid », and stops nothing; the code stays unused, and the genuine offer still stops
    /// the recovery.
    /// </summary>
    [Fact]
    public async Task AnOfferWhoseTicketIsAlteredMissingOrAnotherFlowsStopsNothing()
    {
        await using var run = await RunAsync(day: 8, month: 3);
        var (p1, e1) = (NewPhone(), Run.NewEmail());
        var account = await run.SeedAsync(e1, p1);
        Assert.Equal(HttpStatusCode.Accepted, await SendAsync(run, await run.IdentityTokenAsync(e1), HttpMethod.Post, PersonRequests.Recoveries, new { removes = new[] { p1 } }));
        var code = await run.RequestCodeAsync(p1);
        var suspended = await run.Browser.PostAsync(code.Page.Fields("verify", ("code", code.Code)));
        var other = new PagesBrowser(run.Client);
        var free = await run.RequestCodeAsync(Run.NewEmail(), other);
        var question = await other.PostAsync(free.Page.Fields("verify", ("code", free.Code)));
        var otherTicket = question.Forms.SelectMany(form => form).First(field => field.Key == "ticket").Value;
        var ticket = Assert.Single(suspended.Forms.SelectMany(form => form), field => field.Key == "ticket").Value;

        foreach (var altered in new[]
                 {
                     suspended.With("ticket", ticket[..^2] + (ticket[^2] == 'A' ? "B" : "A") + ticket[^1]).Fields("stop"),
                     suspended.Without("ticket").Fields("stop"),
                     suspended.With("ticket", otherTicket).Fields("stop"),
                 })
        {
            var refused = await run.Browser.PostAsync(altered);
            Assert.Contains(NoLongerValid, refused.Text, StringComparison.Ordinal);
            Assert.Equal(["false|0"], await run.ChallengeAsync(p1));
            Assert.Equal(["-"], await run.ReadAsync($"select coalesce(outcome, '-') from identity.recoveries where account_id = '{account}'"));
        }

        Assert.Contains(RecoveryStopped, (await run.Browser.PostAsync(suspended.Fields("stop"))).Text, StringComparison.Ordinal);
        Assert.Equal(["stopped"], await run.ReadAsync($"select outcome from identity.recoveries where account_id = '{account}'"));
    }
}
