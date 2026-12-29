using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Features.FoundingReferences.Get;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Features.Tests;

/// <summary>The handler that gives the reference to found with, against fake ports (contract.md §2).</summary>
public sealed class GetFoundingReferenceHandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The level is not asked: a caller who does not hold it gets their reference too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BP001_AC_25_TheCallerIsGivenTheReferenceTheStoreGives(bool confirmed)
    {
        var caller = confirmed ? FakeCaller.Confirmed() : FakeCaller.Unconfirmed();
        var references = new FakeFoundingReferenceStore();
        var (proposed, follows) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var outcome = await new GetFoundingReferenceHandler(caller, references).HandleAsync(proposed, follows, Token);

        Assert.Equal(proposed, Assert.IsType<GetFoundingReferenceOutcome.Given>(outcome).Reference.Reference.Id.Value);
        Assert.Equal([(new OrganizationId(proposed), new OrganizationId(follows), caller.Current!.Subject)], references.Calls);
    }

    [Theory]
    [InlineData(true, false, GetFoundingReferenceField.ProposedId)]
    [InlineData(false, true, GetFoundingReferenceField.Follows)]
    [InlineData(true, true, GetFoundingReferenceField.ProposedId, GetFoundingReferenceField.Follows)]
    public async Task BP001_AC_25_AUuidThatIsNotVersion7IsRefusedNamingItsFieldAndNothingIsAsked(
        bool proposedAtFault, bool followsAtFault, params string[] fields)
    {
        var references = new FakeFoundingReferenceStore();

        var outcome = await new GetFoundingReferenceHandler(FakeCaller.Confirmed(), references).HandleAsync(
            proposedAtFault ? Guid.NewGuid() : Guid.CreateVersion7(), followsAtFault ? Guid.NewGuid() : null, Token);

        Assert.Equal(fields, Assert.IsType<GetFoundingReferenceOutcome.Invalid>(outcome).Fields);
        Assert.Empty(references.Calls);
    }

    /// <summary>The proposal alone needs no read; the reference to follow is still looked for, so that every fault is named.</summary>
    [Theory]
    [InlineData(true, GetFoundingReferenceField.ProposedId)]
    [InlineData(false, GetFoundingReferenceField.ProposedId, GetFoundingReferenceField.Follows)]
    public async Task BP001_AC_25_ARefusedProposalStillHasTheReferenceToFollowChecked(bool theirs, params string[] fields)
    {
        var follows = Guid.CreateVersion7();
        var references = new FakeFoundingReferenceStore { Theirs = theirs ? [follows] : [] };

        var outcome = await new GetFoundingReferenceHandler(FakeCaller.Confirmed(), references).HandleAsync(Guid.NewGuid(), follows, Token);

        Assert.Equal(fields, Assert.IsType<GetFoundingReferenceOutcome.Invalid>(outcome).Fields);
        Assert.Empty(references.Calls);
    }

    [Fact]
    public async Task BP001_AC_25_AReferenceToFollowThatIsNotTheCallersIsRefusedNamingFollows()
    {
        var references = new FakeFoundingReferenceStore { Attempt = new FoundingReferenceAttempt.FollowsNotTheirs() };

        var outcome = await new GetFoundingReferenceHandler(FakeCaller.Confirmed(), references).HandleAsync(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Token);

        Assert.Equal([GetFoundingReferenceField.Follows], Assert.IsType<GetFoundingReferenceOutcome.Invalid>(outcome).Fields);
    }

    [Fact]
    public async Task BP001_AC_25_AProposalInUseIsTold()
    {
        var references = new FakeFoundingReferenceStore { Attempt = new FoundingReferenceAttempt.ProposalInUse() };

        var outcome = await new GetFoundingReferenceHandler(FakeCaller.Confirmed(), references).HandleAsync(Guid.CreateVersion7(), null, Token);

        Assert.IsType<GetFoundingReferenceOutcome.ReferenceInUse>(outcome);
    }

    [Fact]
    public async Task ARequestWithoutACallerIsAFault()
    {
        var references = new FakeFoundingReferenceStore();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new GetFoundingReferenceHandler(new FakeCaller(null), references).HandleAsync(Guid.CreateVersion7(), null, Token));

        Assert.Empty(references.Calls);
    }
}
