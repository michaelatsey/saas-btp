using System.Text.RegularExpressions;
using SaasBtp.Identity.Domain.Codes;
using SaasBtp.Identity.Domain.Contacts;
using SaasBtp.Identity.Domain.Messages;

namespace SaasBtp.Identity.Domain.Tests.Messages;

/// <summary>
/// The rendering of every message of contract.md section 7, for SMS and e-mail: within the segments
/// section 7 states, with the subject and footer of its kind, its placeholders masked and bounded,
/// and no value its text does not name.
/// </summary>
public sealed partial class MessageRenderingTests
{
    public static TheoryData<MessageKind> Kinds() => new(ContractMessages.Order);

    private static readonly HashSet<MessageKind> CodeKinds =
        [MessageKind.Code, MessageKind.StopCode, MessageKind.AssistedRequestCode];

    private static readonly HashSet<MessageKind> StopLinkKinds =
        [MessageKind.RecoveryRequestedWithStopLink, MessageKind.AssistedRecoveryRequested];

    /// <summary>
    /// Section 7's own method (Done when 1): each text substituted with every placeholder at the
    /// maximum section 7 states, in GSM-7's basic set, and counted.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void BP002_Contract7_EachSmsAtTheStatedMaximumsHasTheStatedSegments(MessageKind kind)
    {
        var maximums = new Dictionary<string, string>
        {
            ["nom"] = new('N', 12),
            ["code"] = new('1', 8),
            ["date"] = "01/01/2026 à 12:00 GMT",
            ["échéance"] = "08/01/2026 à 12:00 GMT",
            ["contact"] = new('c', 25),
            ["lien"] = new('l', 50),
            ["tél"] = "+" + new string('1', 15),
            ["e-mail"] = new('e', 25),
            ["retraits"] = new('r', 50),
            ["ajouts"] = new('a', 50),
            ["page"] = new('p', 40),
        };

        var text = Placeholder().Replace(MessageTexts.Sms(kind), m => maximums[m.Groups[1].Value]);

        Assert.DoesNotContain("{", text, StringComparison.Ordinal);
        Assert.Equal(new SmsCount(SmsEncoding.Gsm7, ContractMessages.Sms(kind).Segments), SmsSegments.Count(text));
    }

    /// <summary>
    /// The same count through the factories and the renderer, at the maximum a message can reach:
    /// a 25-character masked contact, <c>{ajouts}</c> one masked contact (25, so never cut),
    /// <c>{retraits}</c> cut to 50, a 50-character link, the page on the longest origin, settings at their bounds.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void BP002_Contract7_EachSmsRenderedAtItsReachableMaximumHasTheStatedSegments(MessageKind kind)
    {
        var renderer = new MessageRenderer(Inputs.AtMaximumSettings);
        var inputs = Inputs.AtTheirMaximum();


        var sms = renderer.Sms(inputs.Build(kind));

        Assert.Equal(SmsEncoding.Gsm7, sms.Encoding);
        Assert.Equal(ContractMessages.Sms(kind).Segments, sms.Segments);
        Assert.Equal(SmsSegments.Count(sms.Text), new SmsCount(sms.Encoding, sms.Segments));
    }

    /// <summary>
    /// A contact outside GSM-7's basic set, the case contract.md section 7 states and gives as its
    /// example: the renderer counts the text it renders, with the encoding it requires, and changes
    /// nothing in it to fit.
    /// </summary>
    [Fact]
    public void BP002_Contract7_AContactOutsideGsm7IsCountedAsRenderedAndNotChanged()
    {
        var renderer = new MessageRenderer(Inputs.AtMaximumSettings);
        var contact = Contact("ê@abcdefghijklmnop.com");

        var sms = renderer.Sms(Message.ContactAdded(contact, Inputs.Date));

        Assert.Contains("ê***@abcdefghijklmnop.com a été ajouté", sms.Text, StringComparison.Ordinal);
        Assert.Equal(SmsEncoding.Ucs2, sms.Encoding);
        Assert.Equal(3, sms.Segments);
    }

    /// <summary>
    /// Done when 2, and the exact output of every message: the SMS is the contract's row, each
    /// placeholder filled here with the fixture's value; the e-mail has the subject the contract
    /// assigns to its kind, and its body is that SMS text, the stop-link sentence for a pending
    /// recovery's notice with a stop link, then the footer of its kind, as the contract writes them.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void BP002_Contract7_EachSmsAndEmailIsTheContractsTextFilled(MessageKind kind)
    {
        var renderer = new MessageRenderer(Inputs.Settings);
        var inputs = Inputs.Sentinels();
        var message = inputs.Build(kind);

        var sms = renderer.Sms(message);
        var email = renderer.Email(message);

        var expectedSms = Fill(ContractMessages.Sms(kind).Text, inputs.Values);
        var footer = Fill(CodeKinds.Contains(kind) ? ContractMessages.CodeFooter : ContractMessages.NoticeFooter, inputs.Values);
        var expectedBody = StopLinkKinds.Contains(kind)
            ? expectedSms + "\n\n" + ContractMessages.StopLinkSentence + "\n\n" + footer
            : expectedSms + "\n\n" + footer;

        Assert.Equal(expectedSms, sms.Text);
        Assert.Equal(ContractMessages.Subject(kind), email.Subject);
        Assert.Equal(expectedBody, email.Body);
    }

    /// <summary>
    /// The stop-link notice as a send renders it: kept without its link, then given the link of a drawn secret
    /// (ADR-ARCH-077), every value at the maximum it can reach and the link at its 50 characters.
    /// </summary>
    [Fact]
    public void BP002_Contract7_TheStopLinkNoticeSentAtItsMaximumsIsTheContractsText()
    {
        var settings = MessageSettings.Create("Plateforme12", "+498001234567890", "operateurs1@plateforme.ci", "https://id.btp-abc.com").Value;
        var link = StopLink.Create($"{settings.IdentityOrigin}/stop#{StopSecret.Draw().Text}", settings).Value;
        var content = NoticeContent.RecoveryRequestedWithStopLink(
            Inputs.Date,
            Inputs.Effect,
            Removals.Of([Contact("carla@chantiers-abidjan.ci"), Contact("dado@chantiers-abidjan.ci")], factorRemoved: true),
            Contact("bruno@chantiers-abidjan.ci"));
        var renderer = new MessageRenderer(settings);

        var sms = renderer.Sms(content.ToMessage(link));
        var email = renderer.Email(content.ToMessage(link));

        var expected = "Plateforme12 : récupération de votre compte demandée le 19/07/2031 à 06:42 GMT, effet le "
            + "26/07/2031 à 06:42 GMT : retire c***@chantiers-abidjan.ci, d***@chantiers-abidj..., ajoute "
            + $"b***@chantiers-abidjan.ci. Si ce n'est pas vous, stoppez-la : {link.Value} Aide : +498001234567890, operateurs1@plateforme.ci";
        Assert.Equal(StopLink.MaxLength, link.Value.Length);
        Assert.Equal(expected, sms.Text);
        Assert.Equal((SmsEncoding.Gsm7, 3), (sms.Encoding, sms.Segments));
        Assert.Equal("Récupération demandée", email.Subject);
        Assert.Equal(
            expected
                + "\n\nLe lien ouvre une page qui envoie un code d'arrêt à ce contact. Il fonctionne sans vous connecter, même si ce contact est bloqué."
                + "\n\n" + Fill(ContractMessages.NoticeFooter, new() { ["nom"] = "Plateforme12", ["tél"] = "+498001234567890", ["e-mail"] = "operateurs1@plateforme.ci" }),
            email.Body);
    }

    [Fact]
    public void BP002_Contract7_ALinkWithAnExtensionCharacterIsCountedAsRendered()
    {
        var renderer = new MessageRenderer(Inputs.Settings);
        var link = StopLink.Create("https://id.btp.ci/stop#se~cret", Inputs.Settings).Value;

        var sms = renderer.Sms(Message.AssistedRecoveryRequested(Inputs.Date, Inputs.Effect, link));

        Assert.Contains("stoppez-la : https://id.btp.ci/stop#se~cret Aide", sms.Text, StringComparison.Ordinal);
        Assert.Equal(SmsEncoding.Gsm7, sms.Encoding);
        Assert.Equal(SmsSegments.Count(sms.Text), new SmsCount(sms.Encoding, sms.Segments));
    }

    [Fact]
    public void BP002_Contract7_AConfiguredNameOutsideGsm7IsCountedAsRendered()
    {
        var renderer = new MessageRenderer(MessageSettings.Create("Bâtir", "+2252722204000", "operateur@sentinel.ci", "https://id.btp.ci").Value);

        var sms = renderer.Sms(Message.Code(CodeOf("04091977")));

        Assert.StartsWith("Bâtir : votre code est 04091977.", sms.Text, StringComparison.Ordinal);
        Assert.Equal(SmsEncoding.Ucs2, sms.Encoding);
        Assert.Equal(2, sms.Segments);
    }

    /// <summary>
    /// Done when 4: every value given is a distinct sentinel; each rendered text holds the sentinel of
    /// exactly the placeholders the contract's text names, and never an unmasked contact.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kinds))]
    public void BP002_Contract7_NoRenderedMessageCarriesAValueItDoesNotName(MessageKind kind)
    {
        var renderer = new MessageRenderer(Inputs.Settings);
        var inputs = Inputs.Sentinels();
        var message = inputs.Build(kind);

        var sms = renderer.Sms(message).Text;
        var email = renderer.Email(message);
        var smsTemplate = ContractMessages.Sms(kind).Text;
        var bodyTemplate = smsTemplate + (CodeKinds.Contains(kind) ? ContractMessages.CodeFooter : ContractMessages.NoticeFooter);

        foreach (var (placeholder, value) in inputs.Values)
        {
            Assert.True(
                smsTemplate.Contains("{" + placeholder + "}", StringComparison.Ordinal) == sms.Contains(value, StringComparison.Ordinal),
                $"SMS of {kind}: {{{placeholder}}} ('{value}') named {smsTemplate.Contains("{" + placeholder + "}", StringComparison.Ordinal)}, rendered {sms.Contains(value, StringComparison.Ordinal)}.");
            Assert.True(
                bodyTemplate.Contains("{" + placeholder + "}", StringComparison.Ordinal) == email.Body.Contains(value, StringComparison.Ordinal),
                $"E-mail of {kind}: {{{placeholder}}} ('{value}') named {bodyTemplate.Contains("{" + placeholder + "}", StringComparison.Ordinal)}, rendered {email.Body.Contains(value, StringComparison.Ordinal)}.");
            Assert.DoesNotContain(value, email.Subject, StringComparison.Ordinal);
        }

        foreach (var unmasked in inputs.Unmasked)
        {
            Assert.DoesNotContain(unmasked, sms, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(unmasked, email.Body, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(Inputs.Secret, renderer.Sms(message).ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Inputs.Secret, email.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(inputs.Values["code"], message.ToString() + renderer.Sms(message).ToString() + email.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void BP002_Contract7_ARenderedSmsIsBuiltOnlyByTheRenderer()
    {
        // Its count cannot be set apart from its text: no public constructor, no settable property.
        Assert.Empty(typeof(RenderedSms).GetConstructors());
        Assert.Empty(typeof(RenderedEmail).GetConstructors());
        Assert.All(typeof(RenderedSms).GetProperties(), p => Assert.Null(p.SetMethod));
        Assert.All(typeof(RenderedEmail).GetProperties(), p => Assert.Null(p.SetMethod));
    }

    [Fact]
    public void BP002_Contract7_RemovalsAreCutTo50CharactersWithDots()
    {
        // 25 + 2 + 24 = 51 characters: cut to the first 47, then "...".
        var removals = Removals.Of([Contact("alice@chantiers-abidjan.ci"), Contact("bruno@chantiers-abidja.ci")], factorRemoved: false);

        var sms = Render(Message.RecoveryTookEffect(Inputs.Date, removals, added: null));

        Assert.Contains(": retiré a***@chantiers-abidjan.ci, b***@chantiers-abidj.... Si ce", sms, StringComparison.Ordinal);
    }

    [Fact]
    public void BP002_Contract7_RemovalsOf50CharactersAreNotCut()
    {
        // 24 + 2 + 24 = 50 characters.
        var removals = Removals.Of([Contact("alice@chantiers-abidja.ci"), Contact("bruno@chantiers-abidja.ci")], factorRemoved: false);

        var sms = Render(Message.RecoveryTookEffect(Inputs.Date, removals, added: null));

        Assert.Contains(": retiré a***@chantiers-abidja.ci, b***@chantiers-abidja.ci. Si ce", sms, StringComparison.Ordinal);
    }

    [Fact]
    public void BP002_Contract7_RemovalsListTheContactsInTheirOrderThenTheFactor()
    {
        var removals = Removals.Of([Contact("+2250747318432"), Contact("alice@exemple.com")], factorRemoved: true);

        var sms = Render(Message.RecoveryTookEffect(Inputs.Date, removals, Contact("bruno@exemple.com")));

        Assert.Contains(": retiré +225 ****8432, a***@exemple.com, codes de secours, ajouté b***@exemple.com. Si ce", sms, StringComparison.Ordinal);
    }

    [Fact]
    public void BP002_Contract7_TheCutCountsCharactersAndNeverSplitsASurrogatePair()
    {
        // The second contact's domain is 17 letters outside the basic plane, then ".ci": the 47
        // characters kept end on the 15th of them, whole, where 47 UTF-16 units would split one.
        var letters = string.Concat(Enumerable.Repeat("\U0001D4B7", 17));
        var removals = Removals.Of([Contact("alice@chantiers-abidjan.ci"), Contact("b@" + letters + ".ci")], factorRemoved: false);

        var sms = Render(Message.RecoveryTookEffect(Inputs.Date, removals, added: null));

        var kept = string.Concat(Enumerable.Repeat("\U0001D4B7", 15));
        Assert.Contains(": retiré a***@chantiers-abidjan.ci, b***@" + kept + ".... Si ce", sms, StringComparison.Ordinal);
    }

    [Fact]
    public void BP002_Contract7_RemovalsHoldAtLeastOneItem()
    {
        Assert.Throws<ArgumentException>(() => Removals.Of([], factorRemoved: false));
    }

    [Fact]
    public void BP002_Contract7_WithoutAnAdditionTheClauseIsLeftOut()
    {
        var removals = Removals.Of([Contact("alice@exemple.com")], factorRemoved: false);

        var withLink = Render(Message.RecoveryRequestedWithStopLink(Inputs.Date, Inputs.Effect, removals, added: null, Inputs.Link));
        var cancelOnly = Render(Message.RecoveryRequestedCancelOnly(Inputs.Date, Inputs.Effect, removals, added: null));
        var tookEffect = Render(Message.RecoveryTookEffect(Inputs.Date, removals, added: null));

        Assert.Contains(": retire a***@exemple.com. Si ce n'est pas vous, stoppez-la", withLink, StringComparison.Ordinal);
        Assert.Contains(": retire a***@exemple.com. Pour l'annuler", cancelOnly, StringComparison.Ordinal);
        Assert.Contains(": retiré a***@exemple.com. Si ce n'est pas vous", tookEffect, StringComparison.Ordinal);
        Assert.DoesNotContain("ajout", withLink + cancelOnly + tookEffect, StringComparison.Ordinal);
    }

    [Fact]
    public void BP002_Contract7_ADateIsWrittenInGmt()
    {
        var at = new DateTimeOffset(2027, 3, 5, 16, 7, 59, TimeSpan.FromHours(2));

        var sms = Render(Message.FactorRegistered(at));

        Assert.Contains("le 05/03/2027 à 14:07 GMT.", sms, StringComparison.Ordinal);
        Assert.Equal(22, "05/03/2027 à 14:07 GMT".Length);
    }

    [Fact]
    public void BP002_Contract7_AnInstantNeverSetIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Message.FactorRegistered(default));
        Assert.Throws<ArgumentOutOfRangeException>(() => Message.RecoveryRequestedCancelOnly(
            Inputs.Date, default, Removals.Of([Contact("alice@exemple.com")], false), added: null));
    }

    [Fact]
    public void BP002_Contract7_ACodeIsItsDigits()
    {
        var code = CodeOf("04091977");

        Assert.StartsWith("Plateforme : votre code est 04091977. Il expire", Render(Message.Code(code)), StringComparison.Ordinal);
        Assert.Contains(
            "Saisissez-le sur https://id.btp.ci/assisted .",
            Render(Message.AssistedRequestCode(code, RequesterPage.Create("https://id.btp.ci/assisted", Inputs.Settings).Value)),
            StringComparison.Ordinal);
    }

    private static string Render(Message message) => new MessageRenderer(Inputs.Settings).Sms(message).Text;

    private static Contact Contact(string written) => Readers.InStaging().Read(written).Value;

    private static string Fill(string template, Dictionary<string, string> values) =>
        Placeholder().Replace(template, m => values[m.Groups[1].Value]);

    private static SignInCode CodeOf(string digits)
    {
        Assert.True(SignInCode.TryParse(digits, out var code));
        return code;
    }

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex Placeholder();

    /// <summary>The values a message is built from, and the placeholder each one fills.</summary>
    private sealed class Inputs
    {
        public const string Secret = "LienSecretSentinel0123";

        public static readonly MessageSettings Settings =
            MessageSettings.Create("Plateforme", "+2252722204000", "operateur@sentinel.ci", "https://id.btp.ci").Value;

        /// <summary>Every configured value at its bound, the identity origin at the 22 characters a stop link leaves it.</summary>
        public static readonly MessageSettings AtMaximumSettings =
            MessageSettings.Create("Plateforme12", "+498001234567890", "operateurs1@plateforme.ci", "https://id.btp-abc.com").Value;

        public static readonly DateTimeOffset Date = new(2031, 7, 19, 8, 42, 0, TimeSpan.FromHours(2));

        public static readonly DateTimeOffset Effect = new(2031, 7, 26, 6, 42, 0, TimeSpan.Zero);

        public static readonly StopLink Link = StopLink.Create("https://id.btp.ci/stop#" + Secret, Settings).Value;

        private Inputs(SignInCode code, Contact contact, Removals removals, Contact added, StopLink link, RequesterPage page)
        {
            Code = code;
            Contact = contact;
            Removals = removals;
            Added = added;
            LinkValue = link;
            Page = page;
        }

        public SignInCode Code { get; }

        public Contact Contact { get; }

        public Removals Removals { get; }

        public Contact Added { get; }

        public StopLink LinkValue { get; }

        public RequesterPage Page { get; }

        /// <summary>What each placeholder renders as with these inputs and <see cref="Settings"/>.</summary>
        public Dictionary<string, string> Values { get; } = [];

        /// <summary>The contacts as recorded, which no message may show.</summary>
        public List<string> Unmasked { get; } = [];

        public static Inputs AtTheirMaximum()
        {
            var code = CodeOf("12345678");
            return new Inputs(
                code,
                ContactOf("alice@chantiers-abidjan.ci"),
                Removals.Of([ContactOf("carla@chantiers-abidjan.ci"), ContactOf("dado@chantiers-abidjan.ci")], factorRemoved: true),
                ContactOf("bruno@chantiers-abidjan.ci"),
                StopLink.Create("https://id.btp-abc.com/stop#" + new string('s', StopSecret.Length), AtMaximumSettings).Value,
                RequesterPage.Create("https://id.btp-abc.com/assisted", AtMaximumSettings).Value);
        }

        public static Inputs Sentinels()
        {
            var code = CodeOf("97531864");
            var inputs = new Inputs(
                code,
                ContactOf("contact@sentinel-contact.ci"),
                Removals.Of([ContactOf("retrait@sentinel-retrait.ci")], factorRemoved: false),
                ContactOf("ajout@sentinel-ajout.ci"),
                Link,
                RequesterPage.Create("https://id.btp.ci/assisted", Settings).Value);

            inputs.Values["nom"] = Settings.PlatformName;
            inputs.Values["tél"] = Settings.OperatorPhone;
            inputs.Values["e-mail"] = Settings.OperatorEmail;
            inputs.Values["code"] = "97531864";
            inputs.Values["date"] = "19/07/2031 à 06:42 GMT";
            inputs.Values["échéance"] = "26/07/2031 à 06:42 GMT";
            inputs.Values["contact"] = "c***@sentinel-contact.ci";
            inputs.Values["retraits"] = "r***@sentinel-retrait.ci";
            inputs.Values["ajouts"] = "a***@sentinel-ajout.ci";
            inputs.Values["lien"] = "https://id.btp.ci/stop#" + Secret;
            inputs.Values["page"] = "https://id.btp.ci/assisted";
            inputs.Unmasked.AddRange(["contact@sentinel-contact.ci", "retrait@sentinel-retrait.ci", "ajout@sentinel-ajout.ci"]);
            return inputs;
        }

        public Message Build(MessageKind kind) => kind switch
        {
            MessageKind.Code => Message.Code(Code),
            MessageKind.StopCode => Message.StopCode(Code),
            MessageKind.ContactAdded => Message.ContactAdded(Contact, Date),
            MessageKind.ContactRemoved => Message.ContactRemoved(Contact, Date),
            MessageKind.ContactChanged => Message.ContactChanged(Contact, Date),
            MessageKind.FactorRegistered => Message.FactorRegistered(Date),
            MessageKind.FactorReplaced => Message.FactorReplaced(Date),
            MessageKind.FactorRemoved => Message.FactorRemoved(Date),
            MessageKind.RecoveryRequestedWithStopLink => Message.RecoveryRequestedWithStopLink(Date, Effect, Removals, Added, LinkValue),
            MessageKind.RecoveryRequestedCancelOnly => Message.RecoveryRequestedCancelOnly(Date, Effect, Removals, Added),
            MessageKind.AssistedRecoveryRequested => Message.AssistedRecoveryRequested(Date, Effect, LinkValue),
            MessageKind.RecoveryTookEffect => Message.RecoveryTookEffect(Date, Removals, Added),
            MessageKind.RecoveryStopped => Message.RecoveryStopped(Date),
            MessageKind.RecoveryCancelled => Message.RecoveryCancelled(Date),
            MessageKind.RecoveryDidNotTakeEffect => Message.RecoveryDidNotTakeEffect(Date),
            MessageKind.AccountEnded => Message.AccountEnded(Contact, Date),
            MessageKind.AssistedRequestCode => Message.AssistedRequestCode(Code, Page),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

        private static Contact ContactOf(string written) => Readers.InStaging().Read(written).Value;
    }
}
