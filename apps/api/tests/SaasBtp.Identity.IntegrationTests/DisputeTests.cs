using System.Globalization;
using System.Text.Json.Nodes;
using static SaasBtp.Identity.IntegrationTests.AssistedRequests;
using static SaasBtp.Identity.IntegrationTests.ContactAdditionTests;

namespace SaasBtp.Identity.IntegrationTests;

/// <summary>
/// The operator console's disputes (TSK-8; contract.md §3.4; BP002-AC-60; ADR-ARCH-050 decision 2; ADR-ARCH-081; #288):
/// a dispute is recorded against the notice named by the contact that received it, its subject and the <c>{date}</c> it
/// shows, with the operator and the time, the person directed to a path, and no account changed; the read shows the
/// disputed account's notices and statuses, recipients masked, and nothing of another account; no console operation
/// changes a means or a recovery.
/// </summary>
public sealed class DisputeTests(ReadinessDatabase database) : IClassFixture<ReadinessDatabase>
{
    private const string DisputesPath = "/console/disputes";

    private const string Reported = "Je n'ai pas ajouté ce numéro.";

    /// <summary>
    /// BP002-AC-60: Awa holds P1 and E1; P2 is added and E1 receives « Contact ajouté »; she does not recognize it. The
    /// operator records the dispute against that notice, with the operator and the time, directs her to remove P2, and
    /// her account is unchanged.
    /// </summary>
    [Fact]
    public async Task BP002_AC_60_ADisputeOfP2AddedIsRecordedDirectedAndChangesNoAccount()
    {
        await using var bench = await StartAsync(21);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var awa = await bench.SignInAsync(p1, e1);
        await bench.RequestCodeAsync(awa, p2, Pass());
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, p2, bench.LastCodeTo(p2))).Status);
        var addedAt = bench.Clock.Now;
        var notice = Assert.Single(await bench.ReadAsync(
            "select id::text from identity.notices where account_id = @id and recipient_value = @e1 and kind = 'contact_added'",
            ("id", awa.Account), ("e1", e1)));
        bench.Clock.Advance(TimeSpan.FromDays(1));
        var (console, operatorAccount) = await OperatorAsync(bench);
        var before = await MeansAsync(bench, awa.Account);

        var recorded = await DisputeAsync(console, e1, "Contact ajouté", addedAt, "remove_contact");

        Assert.Equal(HttpStatusCode.Created, recorded.Status);
        var body = JsonNode.Parse(recorded.Body)!;
        Assert.Equal("La contestation est enregistrée. Indiquez à la personne le chemin choisi.", body["text"]!.GetValue<string>());
        var location = body["location"]!.GetValue<string>();
        Assert.Equal(
            [$"{notice}|{Reported}|remove_contact|{operatorAccount}|{bench.Clock.Now.ToUniversalTime():O}"],
            await bench.ReadAsync(
                """
                select notice_id::text || '|' || reported || '|' || path || '|' || operator_id::text || '|'
                    || to_char(recorded_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US') || '0+00:00'
                from identity.dispute_records where id = @id
                """,
                ("id", Guid.Parse(location[(DisputesPath.Length + 1)..], CultureInfo.InvariantCulture))));
        Assert.Equal(before, await MeansAsync(bench, awa.Account));

        var read = await console.GetAsync(location);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Contains("Retirer ce contact de son compte", WebUtility.HtmlDecode(read.Body), StringComparison.Ordinal);
        Assert.Equal(before, await MeansAsync(bench, awa.Account));
    }

    [Fact]
    public async Task ADR_ARCH_081_ADisputeWithNoMatchingNoticeRecordsNothing()
    {
        await using var bench = await StartAsync(22);
        var (p1, e1, p2) = (Phone(), Email(), Phone());
        var awa = await bench.SignInAsync(p1, e1);
        await bench.RequestCodeAsync(awa, p2, Pass());
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, p2, bench.LastCodeTo(p2))).Status);
        var addedAt = bench.Clock.Now;
        var (console, _) = await OperatorAsync(bench);

        foreach (var (contact, subject, date) in new[]
                 {
                     (e1, "Contact ajouté", addedAt.AddMinutes(1)),
                     (e1, "Contact retiré", addedAt),
                     (Email(), "Contact ajouté", addedAt),
                 })
        {
            var refused = await DisputeAsync(console, contact, subject, date, "remove_contact");

            Assert.Equal(HttpStatusCode.NotFound, refused.Status);
            Assert.Equal(
                "Aucun avis ne correspond à ce contact, cet objet et cette date. Rien n'a été enregistré.",
                JsonNode.Parse(refused.Body)!["text"]!.GetValue<string>());
        }

        Assert.Equal(
            ["0"],
            await bench.ReadAsync(
                "select count(*)::text from identity.dispute_records d join identity.notices n on n.id = d.notice_id where n.account_id = @id",
                ("id", awa.Account)));
    }

    /// <summary>
    /// The read shows the disputed account's notices, each recipient masked, with its delivery status, and nothing of
    /// another account's; a dispute that does not exist, or an id that is not one, is 404 with no body.
    /// </summary>
    [Fact]
    public async Task ADR_ARCH_050_Decision2_TheReadShowsTheNoticesAndStatusesOfTheDisputedAccountOnly()
    {
        await using var bench = await StartAsync(23);
        var (awaP1, awaE1, awaP2) = (Phone(), Email(), Phone());
        var awa = await bench.SignInAsync(awaP1, awaE1);
        await bench.RequestCodeAsync(awa, awaP2, Pass());
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, awaP2, bench.LastCodeTo(awaP2))).Status);
        var awaAddedAt = bench.Clock.Now;
        var (koffiP1, koffiP2) = (Phone(), Phone());
        var koffi = await bench.SignInAsync(koffiP1);
        await bench.RequestCodeAsync(koffi, koffiP2, Pass());
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(koffi, koffiP2, bench.LastCodeTo(koffiP2))).Status);
        await bench.NoticeSmsEventuallyAsync(awaP1);
        await bench.NoticeSmsEventuallyAsync(koffiP1);
        await StatusAsync(bench, awa.Account, "delivered");
        await StatusAsync(bench, koffi.Account, "undelivered");
        var (console, _) = await OperatorAsync(bench);

        var recorded = await DisputeAsync(console, awaE1, "Contact ajouté", awaAddedAt, "self_service_recovery");
        var answer = await console.GetAsync(JsonNode.Parse(recorded.Body)!["location"]!.GetValue<string>());
        var read = WebUtility.HtmlDecode(answer.Body);

        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Contains("+225 ****" + awaP1[^4..], read, StringComparison.Ordinal);
        Assert.Contains("a***@example.ci", read, StringComparison.Ordinal);
        Assert.Contains("SMS : delivered", read, StringComparison.Ordinal);
        Assert.DoesNotContain(awaP1, read, StringComparison.Ordinal);
        Assert.DoesNotContain(awaE1, read, StringComparison.Ordinal);
        Assert.DoesNotContain("****" + koffiP1[^4..], read, StringComparison.Ordinal);
        Assert.DoesNotContain("undelivered", read, StringComparison.Ordinal);

        var unknown = await console.GetAsync($"{DisputesPath}/{Guid.CreateVersion7():D}");
        Assert.Equal((HttpStatusCode.NotFound, ""), (unknown.Status, unknown.Body));
        var notAnId = await console.GetAsync($"{DisputesPath}/not-an-id");
        Assert.Equal((HttpStatusCode.NotFound, ""), (notAnId.Status, notAnId.Body));
    }

    [Theory]
    [InlineData(MessageKindText.StopLink)]
    [InlineData(MessageKindText.CancelOnly)]
    public async Task ADR_ARCH_081_ARequestedRecoverysNoticeIsDisputedByItsOneSubjectWhicheverItsKind(string kind)
    {
        await using var bench = await StartAsync(kind == MessageKindText.StopLink ? 24 : 25);
        var e1 = Email();
        var account = await bench.SeedAsync(e1);
        var shownAt = bench.Clock.Now;
        var notice = Guid.CreateVersion7();
        await ExecuteAsync(
            """
            insert into identity.notices
              (id, account_id, recipient_kind, recipient_value, recipient_normalized_value, kind, content, event_at,
               retry_rule, recovery_id, recorded_at, attempts, next_attempt_at)
            select @id, @account, 'email', contact.value, contact.normalized_value, @kind, jsonb_build_object('date', @date::text), @at,
                   'recovery', @recovery, @at, 0, @at
            from identity.contacts as contact where contact.account_id = @account and contact.value = @e1
            """,
            ("id", notice), ("account", account), ("e1", e1), ("kind", kind),
            ("date", shownAt.ToUniversalTime().ToString("dd'/'MM'/'yyyy 'à' HH':'mm 'GMT'", CultureInfo.InvariantCulture)),
            ("at", shownAt), ("recovery", Guid.CreateVersion7()));
        var (console, _) = await OperatorAsync(bench);

        var recorded = await DisputeAsync(console, e1, "Récupération demandée", shownAt, "assisted_recovery");

        Assert.Equal(HttpStatusCode.Created, recorded.Status);
        Assert.Equal([notice.ToString("D")], await bench.ReadAsync("select notice_id::text from identity.dispute_records where notice_id = @id", ("id", notice)));
    }

    /// <summary>The console operations, each with the answer it gives when it does what it is for.</summary>
    public static TheoryData<string, HttpStatusCode> Operations => new()
    {
        { "shell", HttpStatusCode.OK },
        { "assisted form", HttpStatusCode.OK },
        { "dispute form", HttpStatusCode.OK },
        { "assisted post", HttpStatusCode.Accepted },
        { "dispute post", HttpStatusCode.Created },
        { "dispute read", HttpStatusCode.OK },
        { "sign-out", HttpStatusCode.NoContent },
        { "sign-in", HttpStatusCode.OK },
        { "enrolment", HttpStatusCode.NoContent },
    };

    /// <summary>
    /// contract.md §3.4, "The console cannot add, remove or confirm a means, nor stop or speed up a recovery": each console
    /// operation, carried out with the answer it gives when it does what it is for, on an account that holds a pending
    /// assisted recovery and whose notice a dispute names, leaves its contacts, its factor, its sessions, and its recovery,
    /// its outcome and the instant it may take effect included, as they were.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operations))]
    public async Task BP002_Contract3_4_NoConsoleOperationChangesAMeansOrARecovery(string operation, HttpStatusCode expected)
    {
        await using var bench = await StartAsync(26);
        var (p1, e1, p2, p3) = (Phone(), Email(), Phone(), Phone());
        var awa = await bench.SignInAsync(p1, e1);
        await bench.RequestCodeAsync(awa, p2, Pass());
        Assert.Equal(HttpStatusCode.Created, (await bench.AddAsync(awa, p2, bench.LastCodeTo(p2))).Status);
        var addedAt = bench.Clock.Now;
        var (console, _) = await OperatorAsync(bench);
        Assert.Equal(HttpStatusCode.Accepted, (await RecordAsync(console, p1, p3)).Status);
        Assert.Contains(Recorded, (await ConfirmAsync(bench.Person.Client, p3, bench.LastCodeTo(p3))).Text, StringComparison.Ordinal);
        var dispute = await DisputeAsync(console, e1, "Contact ajouté", addedAt, "remove_contact");
        Assert.Equal(HttpStatusCode.Created, dispute.Status);
        var location = JsonNode.Parse(dispute.Body)!["location"]!.GetValue<string>();
        var before = await MeansAsync(bench, awa.Account);
        Assert.Single(before, row => row.StartsWith("recovery|", StringComparison.Ordinal) && row.Contains("|pending|", StringComparison.Ordinal));

        var answer = operation switch
        {
            "shell" => await console.GetAsync("/console"),
            "assisted form" => await console.GetAsync(ConsolePath),
            "dispute form" => await console.GetAsync(DisputesPath),
            "assisted post" => await RecordAsync(console, p1, Phone()),
            "dispute post" => await DisputeAsync(console, e1, "Contact ajouté", addedAt, "self_service_recovery"),
            "dispute read" => await console.GetAsync(location),
            "sign-out" => await console.PostAsync("/console/sign-out", "{}"),
            "sign-in" => await (await OperatorAsync(bench)).Browser.GetAsync("/console"),
            _ => await EnrolAsync(bench),
        };

        Assert.Equal(expected, answer.Status);
        Assert.Equal(before, await MeansAsync(bench, awa.Account));
    }

    private Task<Bench> StartAsync(int day) => Bench.StartAsync(database, day, configure: Configure);

    private Task<(ConsoleBrowser Browser, Guid Operator)> OperatorAsync(Bench bench) =>
        AssistedRequests.OperatorAsync(bench.Person.Client, bench.Person.Host.Services, database.Migrated.Database.SuperuserConnectionString);

    /// <summary>An enrolment of a new operator's passkey, without its sign-in: the enrolment's answer.</summary>
    private async Task<ConsoleAnswer> EnrolAsync(Bench bench)
    {
        var browser = new ConsoleBrowser(bench.Person.Client);
        using var authenticator = new TestAuthenticator();
        var (_, secret, _) = await ConsoleBrowser.CreateOperatorAsync(
            bench.Person.Host.Services, database.Migrated.Database.SuperuserConnectionString, $"Opératrice {Guid.NewGuid():N}");
        return await browser.EnrolAsync(authenticator, secret);
    }

    /// <summary>The console's dispute post: the date posted as the form's field does, the minute in UTC.</summary>
    private static Task<ConsoleAnswer> DisputeAsync(ConsoleBrowser console, string contact, string subject, DateTimeOffset shown, string path) =>
        console.PostAsync(
            DisputesPath,
            JsonSerializer.Serialize(new
            {
                contact,
                subject,
                date = shown.ToUniversalTime().ToString("yyyy-MM-dd'T'HH':'mm", CultureInfo.InvariantCulture),
                reported = Reported,
                path,
            }));

    /// <summary>Runs a statement as the container's superuser.</summary>
    private async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.Migrated.Database.SuperuserConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A delivery status for every send of the account's notices.</summary>
    private Task StatusAsync(Bench bench, Guid account, string status) =>
        ExecuteAsync(
            """
            insert into identity.delivery_statuses (id, channel, provider_message_id, status, event_id, received_at)
            select gen_random_uuid(), s.channel, s.provider_message_id, @status,
                   case when s.channel = 'email' then gen_random_uuid()::text end, now()
            from identity.notice_sends s join identity.notices n on n.id = s.notice_id
            where n.account_id = @account
            """,
            ("account", account), ("status", status));

    /// <summary>What the account holds that a console operation must not change: contacts, factor, sessions, and recoveries with their outcome and the instant each may take effect.</summary>
    private static Task<List<string>> MeansAsync(Bench bench, Guid account) =>
        bench.ReadAsync(
            """
            select 'contact|' || value || '|' || confirmed_at::text from identity.contacts where account_id = @id
            union all select 'factor|' || id::text from identity.factors where account_id = @id
            union all select 'recovery|' || id::text || '|' || coalesce(outcome, 'pending') || '|' || due_at::text || '|' || requested_at::text
                from identity.recoveries where account_id = @id
            union all select 'session|' || id::text || '|' || status from identity.authorizations where subject = @id::text
            order by 1
            """,
            ("id", account));

    /// <summary>The stored kinds of a requested recovery's two notices.</summary>
    public static class MessageKindText
    {
        public const string StopLink = "recovery_requested_stop_link";

        public const string CancelOnly = "recovery_requested_cancel_only";
    }
}
