using SaasBtp.Access.Domain.Founding;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Workspaces;
using SaasBtp.Access.Features.Organizations.Found;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Features.Tests;

/// <summary>
/// The founding's handler with a <c>replacementId</c> (contract.md §2): its own checks, made with those of the body, then the
/// founding under a reference that must be the caller's, and the next reference asked for only once this one is in use.
/// Without it, see <see cref="FoundCompanyHandlerTests"/>.
/// </summary>
public sealed class FoundCompanyReplacementTests
{
    private const string Valid = "Kouassi BTP";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BP001_AC_21_AReplacementOfAnotherVersionOrEqualToTheReferenceIsAtFaultAndNothingIsWritten()
    {
        var founding = new FakeFoundingStore();
        var handler = new FoundCompanyHandler(FakeCaller.Confirmed(), founding);
        var reference = Guid.CreateVersion7();

        foreach (var replacement in new[] { Guid.NewGuid(), Guid.Empty, reference })
        {
            AssertInvalid(await handler.HandleAsync(reference, Valid, Valid, replacement, Token), FoundCompanyField.ReplacementId);
        }

        AssertNothingAsked(founding);
    }

    [Fact]
    public async Task BP001_AC_21_AReplacementAtFaultIsNamedWithTheOtherFieldsInTheOrderOfTheBody()
    {
        var founding = new FakeFoundingStore();
        var handler = new FoundCompanyHandler(FakeCaller.Confirmed(), founding);
        var notVersion7 = Guid.NewGuid();

        foreach (var replacement in new[] { Guid.NewGuid(), notVersion7 })
        {
            AssertInvalid(
                await handler.HandleAsync(notVersion7, "", " ", replacement, Token),
                FoundCompanyField.OrganizationId, FoundCompanyField.OrganizationName, FoundCompanyField.WorkspaceName, FoundCompanyField.ReplacementId);
        }

        AssertNothingAsked(founding);
    }

    [Fact]
    public async Task ACallerWithoutTheLevelIsRefusedAfterTheReplacementAndBeforeTheReference()
    {
        var founding = new FakeFoundingStore { AttemptUnderTheirs = new FoundingAttempt.ReferenceNotTheirs() };
        var handler = new FoundCompanyHandler(FakeCaller.Unconfirmed(), founding);

        AssertInvalid(await handler.HandleAsync(Guid.CreateVersion7(), Valid, Valid, Guid.NewGuid(), Token), FoundCompanyField.ReplacementId);
        Assert.IsType<FoundCompanyOutcome.NotConfirmed>(
            await handler.HandleAsync(Guid.CreateVersion7(), Valid, Valid, Guid.CreateVersion7(), Token));

        AssertNothingAsked(founding);
    }

    [Fact]
    public async Task BP001_AC_21_TheFoundingIsAskedForUnderAReferenceThatMustBeTheCallers()
    {
        var caller = FakeCaller.Confirmed();
        var founding = new FakeFoundingStore();
        var reference = Guid.CreateVersion7();

        var outcome = await new FoundCompanyHandler(caller, founding).HandleAsync(reference, " Kouassi BTP ", " Siège ", Guid.CreateVersion7(), Token);

        Assert.Equal(reference, Assert.IsType<FoundCompanyOutcome.Founded>(outcome).Company.Organization.Id.Value);
        var call = Assert.Single(founding.CallsUnderTheirs);
        Assert.Equal(
            (reference, "Kouassi BTP", "Siège", caller.Current!.Subject),
            (call.Reference.Value, call.OrganizationName.Value, call.WorkspaceName.Value, call.Founder));
        Assert.Empty(founding.Calls);
        Assert.Empty(founding.NextGiven);
    }

    [Fact]
    public async Task BP001_AC_21_AReferenceThatIsNotTheCallersIsAtFaultAndNoNextOneIsAskedFor()
    {
        var founding = new FakeFoundingStore { AttemptUnderTheirs = new FoundingAttempt.ReferenceNotTheirs() };

        AssertInvalid(await SubmitAsync(founding), FoundCompanyField.OrganizationId);

        Assert.Empty(founding.NextGiven);
        Assert.Empty(founding.OwnedReads);
    }

    [Fact]
    public async Task BP001_AC_21_AnOrganizationTheCallerOwnsUnderNoReferenceOfTheirsIsAReplay()
    {
        var owned = AnOrganization();
        var founding = new FakeFoundingStore { AttemptUnderTheirs = new FoundingAttempt.AlreadyOwned(owned) };

        Assert.Same(owned, Assert.IsType<FoundCompanyOutcome.Replayed>(await SubmitAsync(founding)).Organization);

        Assert.Empty(founding.NextGiven);
    }

    [Fact]
    public async Task BP001_AC_25_AReferenceInUseAsksForTheNextOneAndIsAReplayWhenTheCallerOwnsItsOrganization()
    {
        var caller = FakeCaller.Confirmed();
        var owned = AnOrganization();
        var (reference, replacement) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var others = new FakeFoundingStore { AttemptUnderTheirs = new FoundingAttempt.ReferenceInUse() };
        var theirs = new FakeFoundingStore { AttemptUnderTheirs = new FoundingAttempt.ReferenceInUse(), Owned = owned };

        Assert.IsType<FoundCompanyOutcome.ReferenceInUse>(
            await new FoundCompanyHandler(caller, others).HandleAsync(reference, Valid, Valid, replacement, Token));
        Assert.Same(owned, Assert.IsType<FoundCompanyOutcome.Replayed>(
            await new FoundCompanyHandler(caller, theirs).HandleAsync(reference, Valid, Valid, replacement, Token)).Organization);

        foreach (var founding in new[] { others, theirs })
        {
            var next = Assert.Single(founding.NextGiven);
            Assert.Equal((reference, replacement, caller.Current!.Subject), (next.Reference.Value, next.Replacement.Value, next.Owner));
            Assert.Empty(founding.OwnedReads);
        }
    }

    [Fact]
    public async Task BP001_AC_25_AFailureOfTheRecordingPropagates()
    {
        var failure = new InvalidOperationException("forced by the test");
        var founding = new FakeFoundingStore { AttemptUnderTheirs = new FoundingAttempt.ReferenceInUse(), ReadFailure = failure };

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => SubmitAsync(founding)));
    }

    [Fact]
    public async Task WithoutAReplacementTheReferenceIsNotCheckedAndNoNextOneIsAskedFor()
    {
        var founding = new FakeFoundingStore { ReferenceInUse = true };

        Assert.IsType<FoundCompanyOutcome.ReferenceInUse>(
            await new FoundCompanyHandler(FakeCaller.Confirmed(), founding).HandleAsync(Guid.CreateVersion7(), Valid, Valid, replacementId: null, Token));

        Assert.Single(founding.Calls);
        Assert.Single(founding.OwnedReads);
        Assert.Empty(founding.CallsUnderTheirs);
        Assert.Empty(founding.NextGiven);
    }

    private static Task<FoundCompanyOutcome> SubmitAsync(FakeFoundingStore founding) =>
        new FoundCompanyHandler(FakeCaller.Confirmed(), founding).HandleAsync(Guid.CreateVersion7(), Valid, Valid, Guid.CreateVersion7(), Token);

    private static void AssertInvalid(FoundCompanyOutcome outcome, params string[] fields) =>
        Assert.Equal(fields, Assert.IsType<FoundCompanyOutcome.Invalid>(outcome).Fields);

    private static void AssertNothingAsked(FakeFoundingStore founding)
    {
        Assert.Empty(founding.Calls);
        Assert.Empty(founding.CallsUnderTheirs);
        Assert.Empty(founding.NextGiven);
        Assert.Empty(founding.OwnedReads);
    }

    private static Organization AnOrganization() =>
        CompanyFounding.Found(
            OrganizationId.New(DateTimeOffset.UtcNow),
            OrganizationName.TryCreate(Valid, out var name, out _) ? name : throw new InvalidOperationException(Valid),
            WorkspaceName.TryCreate(Valid, out var workspace, out _) ? workspace : throw new InvalidOperationException(Valid),
            FakeCaller.Confirmed().Current!.Subject,
            founderProfile: null,
            TimeProvider.System).Organization;
}
