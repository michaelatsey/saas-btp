using SaasBtp.Access.Domain.FoundingReferences;
using SaasBtp.Access.Domain.Organizations;
using SaasBtp.Access.Domain.Profiles;

namespace SaasBtp.Access.Domain.Tests;

/// <summary>Which reference an account founds with, and which rank may be recorded (BP001-R8, contract.md §2 and §5).</summary>
public sealed class OutstandingFoundingTests
{
    private static readonly UserId User = Founder.NewUser();

    [Fact]
    public void BP001_AC_25_AnAccountWithoutAReferenceIsGivenTheProposalAtRank1()
    {
        var proposed = NewReference();

        var given = Give([], [], proposed);

        AssertGiven(given, proposed, rank: 1, isNew: true);
        Assert.Equal(User, given!.Reference.UserId);
        Assert.Equal(User.Value.ToString(), given.Reference.CreatedBy.Value);
        Assert.Null(given.Reference.UpdatedAt);
    }

    [Fact]
    public void BP001_AC_25_WithoutFollowsTheHighestRankIsGivenWhetherACompanyCameOfItOrNot()
    {
        var (recorded, owned) = Founded(2);

        var founded = Give(recorded, owned);
        var unused = Give(recorded, owned[..1]);

        AssertGiven(founded, recorded[1].Id, rank: 2, isNew: false, owned[1], owned[0]);
        AssertGiven(unused, recorded[1].Id, rank: 2, isNew: false, null, owned[0]);
    }

    [Fact]
    public void BP001_AC_25_AfterACompanyTheProposalIsGivenAtTheNextRank()
    {
        var (recorded, owned) = Founded(2);
        var proposed = NewReference();

        var given = Give(recorded, owned, proposed, follows: recorded[1].Id);

        AssertGiven(given, proposed, rank: 3, isNew: true, null, owned[1], owned[0]);
    }

    [Fact]
    public void BP001_AC_25_TheRankThatFollowsIsGivenWhenItExistsWithTheCompaniesBeforeItOnly()
    {
        var (recorded, owned) = Founded(3);

        var given = Give(recorded, owned, follows: recorded[0].Id);

        AssertGiven(given, recorded[1].Id, rank: 2, isNew: false, owned[1], owned[0]);
    }

    [Fact]
    public void BP001_AC_25_AnOutstandingReferenceIsGivenAgainWhenItIsTheOneToFollow()
    {
        var (recorded, _) = Founded(1);

        var given = Give(recorded, [], follows: recorded[0].Id);

        AssertGiven(given, recorded[0].Id, rank: 1, isNew: false);
    }

    [Fact]
    public void BP001_AC_25_AReferenceThatIsNotTheAccountsCannotBeFollowed()
    {
        var (recorded, owned) = Founded(1);

        Assert.Null(Give(recorded, owned, follows: NewReference()));
        Assert.Null(Give([], [], follows: NewReference()));
    }

    /// <summary>The proposal already identifies a company the account owns: it is not given as an unused reference.</summary>
    [Fact]
    public void BP001_AC_25_AProposalUnderWhichTheAccountOwnsACompanyIsGivenWithIt()
    {
        var company = Founder.Found(User).Organization;

        AssertGiven(Give([], [company], company.Id), company.Id, rank: 1, isNew: true, company);
    }

    [Fact]
    public void BP001_AC_25_TheReferenceAtARankIsGivenWhateverCameAfterIt()
    {
        var (recorded, owned) = Founded(3);

        AssertGiven(OutstandingFounding.AtRank(2, recorded, owned), recorded[1].Id, rank: 2, isNew: false, owned[1], owned[0]);
        Assert.Null(OutstandingFounding.AtRank(4, recorded, owned));
    }

    [Fact]
    public void BP001_AC_25_AfterAReferenceInUseTheReplacementIsGivenAtTheNextRank()
    {
        var (recorded, _) = Founded(2);
        var replacement = NewReference();

        var next = GiveNext(recorded, recorded[1].Id, replacement);

        Assert.NotNull(next);
        Assert.Equal((replacement, User, 3), (next.Id, next.UserId, next.Rank));
    }

    [Fact]
    public void BP001_AC_25_ARankAlreadyRecordedIsNotGivenAgainAfterAReferenceInUse()
    {
        var (recorded, _) = Founded(3);

        Assert.Null(GiveNext(recorded, recorded[0].Id, NewReference()));
        Assert.Null(GiveNext(recorded, recorded[1].Id, NewReference()));
    }

    [Fact]
    public void BP001_AC_25_NothingFollowsAReferenceInUseThatIsNotTheAccountsNorAReplacementThatIsNotAUuidV7()
    {
        var (recorded, _) = Founded(1);

        Assert.Throws<ArgumentException>(() => GiveNext(recorded, NewReference(), NewReference()));
        Assert.Throws<ArgumentException>(() => GiveNext(recorded, recorded[0].Id, new OrganizationId(Guid.NewGuid())));
    }

    [Fact]
    public void AProposalThatIsNotAUuidV7IsRefused() =>
        Assert.Throws<ArgumentException>(() => Give([], [], new OrganizationId(Guid.NewGuid())));

    [Fact]
    public void BP001_AC_25_AReferenceOffersNoOperationThatChangesIt()
    {
        Assert.Empty(Members.Operations(typeof(FoundingReference)));
        Assert.All(
            [nameof(FoundingReference.UserId), nameof(FoundingReference.Rank)],
            name => Assert.False(Members.IsSettableOutside(typeof(FoundingReference).GetProperty(name)!), $"{name} can be set from outside the type."));
    }

    private static OrganizationId NewReference() => OrganizationId.New(DateTimeOffset.UtcNow);

    private static GivenReference? Give(
        IReadOnlyCollection<FoundingReference> recorded, IReadOnlyCollection<Organization> owned, OrganizationId? proposed = null, OrganizationId? follows = null) =>
        OutstandingFounding.Give(User, recorded, owned, proposed ?? NewReference(), follows, TimeProvider.System);

    private static FoundingReference? GiveNext(
        IReadOnlyCollection<FoundingReference> recorded, OrganizationId inUse, OrganizationId replacement) =>
        OutstandingFounding.GiveNext(User, recorded, inUse, replacement, TimeProvider.System);

    /// <summary>An account whose references, from rank 1, each had a company come of it.</summary>
    private static (FoundingReference[] Recorded, Organization[] Owned) Founded(int count)
    {
        var recorded = new List<FoundingReference>();
        var owned = new List<Organization>();
        for (var rank = 1; rank <= count; rank++)
        {
            var organization = Founder.Found(User).Organization;
            recorded.Add(Give(recorded, owned, organization.Id, rank == 1 ? null : recorded[^1].Id)!.Reference);
            owned.Add(organization);
        }

        return ([.. recorded], [.. owned]);
    }

    private static void AssertGiven(
        GivenReference? given, OrganizationId id, int rank, bool isNew, Organization? organization = null, params Organization[] previous)
    {
        Assert.NotNull(given);
        Assert.Equal((id, rank, isNew), (given.Reference.Id, given.Reference.Rank, given.IsNew));
        Assert.Same(organization, given.Organization);
        Assert.Equal(previous.Select(company => company.Id), given.PreviousOrganizations.Select(company => company.Id));
    }
}
