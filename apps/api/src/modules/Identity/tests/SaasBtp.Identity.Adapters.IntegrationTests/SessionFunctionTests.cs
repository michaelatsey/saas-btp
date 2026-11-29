namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// <c>identity.session_is_active(sid)</c> as the API calls it: as <c>saasbtp_api</c>, in a read-only
/// transaction whose first statement sets the subject from the token (ADR-ARCH-053 decision 5). It is
/// true for a valid authorization of that subject, and false otherwise.
/// </summary>
public sealed class SessionFunctionTests(IdentityDatabase database)
{
    [Fact]
    public async Task AValidAuthorizationOfTheSubjectIsActive()
    {
        var subject = Guid.CreateVersion7();
        var sid = await Authorizations.InsertAsync(database, subject, "valid");

        Assert.True(await Authorizations.SessionIsActiveAsync(database, subject, sid));
    }

    [Fact]
    public async Task AnotherSubjectsAuthorizationIsNotActive()
    {
        var owner = Guid.CreateVersion7();
        var sid = await Authorizations.InsertAsync(database, owner, "valid");

        Assert.False(await Authorizations.SessionIsActiveAsync(database, Guid.CreateVersion7(), sid));
    }

    [Fact]
    public async Task ARevokedAuthorizationIsNotActive()
    {
        var subject = Guid.CreateVersion7();
        var sid = await Authorizations.InsertAsync(database, subject, "revoked");

        Assert.False(await Authorizations.SessionIsActiveAsync(database, subject, sid));
    }

    [Fact]
    public async Task AnAbsentAuthorizationIsNotActive()
    {
        var subject = Guid.CreateVersion7();
        await Authorizations.InsertAsync(database, subject, "valid");

        Assert.False(await Authorizations.SessionIsActiveAsync(database, subject, Guid.CreateVersion7()));
    }
}
