using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Adapters.Persistence;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// An operator's passkey (ADR-ARCH-050 decision 2) stored through the Identity context on PostgreSQL:
/// Identity's schema version 3 maps its data as JSON, which no Microsoft page states for Npgsql, so
/// this test establishes it (ADR-ARCH-053, Consequences).
/// </summary>
public sealed class PasskeyTests(IdentityDatabase database)
{
    [Fact]
    public async Task AnOperatorPasskeyRoundTripsOnPostgreSql()
    {
        await using var module = ModuleServices.Start(database.Identity);
        // Every writer of an Identity user sets its creation audit (sql.md "Audit / lifecycle"), which
        // the record and the schema require.
        var operatorAccount = new AccountUser
        {
            UserName = $"operator-{Guid.NewGuid():N}",
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "passkey-tests",
        };
        var passkey = new UserPasskeyInfo(
            credentialId: [.. Guid.NewGuid().ToByteArray(), 0x01, 0xFF],
            publicKey: [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01],
            createdAt: new DateTimeOffset(2026, 11, 28, 10, 15, 30, 123, TimeSpan.Zero),
            signCount: 42,
            transports: ["internal", "hybrid"],
            isUserVerified: true,
            isBackupEligible: true,
            isBackedUp: false,
            attestationObject: [0xA3, 0x63, 0x66, 0x6D, 0x74],
            clientDataJson: [0x7B, 0x22, 0x74, 0x22, 0x7D])
        {
            Name = "Operator laptop",
        };

        await module.InUnitOfWorkAsync(async services =>
        {
            var accounts = services.GetRequiredService<UserManager<AccountUser>>();
            AssertSucceeded(await accounts.CreateAsync(operatorAccount));
            AssertSucceeded(await accounts.AddOrUpdatePasskeyAsync(operatorAccount, passkey));
        });

        var read = await module.InUnitOfWorkAsync(async services =>
        {
            var accounts = services.GetRequiredService<UserManager<AccountUser>>();
            var found = await accounts.FindByPasskeyIdAsync(passkey.CredentialId);
            Assert.NotNull(found);
            Assert.Equal(operatorAccount.Id, found.Id);
            return Assert.Single(await accounts.GetPasskeysAsync(found));
        });

        Assert.Equal(passkey.CredentialId, read.CredentialId);
        Assert.Equal(passkey.PublicKey, read.PublicKey);
        Assert.Equal(passkey.Name, read.Name);
        Assert.Equal(passkey.CreatedAt, read.CreatedAt);
        Assert.Equal(passkey.SignCount, read.SignCount);
        Assert.Equal(passkey.Transports, read.Transports);
        Assert.Equal(passkey.IsUserVerified, read.IsUserVerified);
        Assert.Equal(passkey.IsBackupEligible, read.IsBackupEligible);
        Assert.Equal(passkey.IsBackedUp, read.IsBackedUp);
        Assert.Equal(passkey.AttestationObject, read.AttestationObject);
        Assert.Equal(passkey.ClientDataJson, read.ClientDataJson);

        // The stored document, as PostgreSQL holds it: one jsonb object whose keys are Identity's
        // property names, so that its shape is fixed alongside its column.
        var stored = await database.ReadAsSuperuserAsync(
            """
            select jsonb_typeof(p.data) || ':' || (select string_agg(k, ',' order by k) from jsonb_object_keys(p.data) k)
            from identity.account_passkeys p
            where p.user_id = @user
            """,
            ("user", operatorAccount.Id));
        Assert.Equal(
            ["object:AttestationObject,ClientDataJson,CreatedAt,IsBackedUp,IsBackupEligible,IsUserVerified,Name,PublicKey,SignCount,Transports"],
            stored);
    }

    private static void AssertSucceeded(IdentityResult result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(error => $"{error.Code}: {error.Description}")));
}
