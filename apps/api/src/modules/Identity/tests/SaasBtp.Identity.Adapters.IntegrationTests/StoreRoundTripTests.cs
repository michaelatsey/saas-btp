using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.EntityFrameworkCore.Models;
using SaasBtp.Identity.Adapters.Persistence;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>
/// <c>saasbtp_identity</c> reads and writes every store table through the module's context, in units
/// of work (ADR-ARCH-053 decisions 1, 3 and 4): one row of each store inserted, read back, updated and
/// deleted.
/// </summary>
public sealed class StoreRoundTripTests(IdentityDatabase database)
{
    [Fact]
    public async Task TheIdentityRoleReadsAndWritesEveryStore()
    {
        await using var module = ModuleServices.Start(database.Identity);
        // Every writer of an Identity user sets its creation audit (sql.md "Audit / lifecycle"), which
        // the record and the schema require.
        var account = new AccountUser
        {
            UserName = $"person-{Guid.NewGuid():N}",
            NormalizedUserName = $"PERSON-{Guid.NewGuid():N}",
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = "store-round-trip-tests",
        };
        var application = new OpenIddictEntityFrameworkCoreApplication<Guid> { ClientId = $"client-{Guid.NewGuid():N}" };
        var authorization = new OpenIddictEntityFrameworkCoreAuthorization<Guid>
        {
            Application = application, Status = "valid", Subject = account.Id.ToString(), Type = "ad-hoc", CreationDate = DateTime.UtcNow,
        };
        var token = new OpenIddictEntityFrameworkCoreToken<Guid>
        {
            Application = application, Authorization = authorization, ReferenceId = $"reference-{Guid.NewGuid():N}",
            Status = "valid", Subject = account.Id.ToString(), Type = "refresh_token", CreationDate = DateTime.UtcNow,
        };
        var scope = new OpenIddictEntityFrameworkCoreScope<Guid> { Name = $"scope-{Guid.NewGuid():N}" };
        var credential = Guid.NewGuid().ToByteArray();

        // Insert.
        await module.InUnitOfWorkAsync(async services =>
        {
            var context = services.GetRequiredService<IdentityStoreDbContext>();
            context.Users.Add(account);
            context.UserClaims.Add(new IdentityUserClaim<Guid> { UserId = account.Id, ClaimType = ClaimTypes.Role, ClaimValue = "operator" });
            context.UserLogins.Add(new IdentityUserLogin<Guid> { UserId = account.Id, LoginProvider = "test", ProviderKey = account.Id.ToString() });
            context.UserTokens.Add(new IdentityUserToken<Guid> { UserId = account.Id, LoginProvider = "test", Name = "token", Value = "value" });
            context.UserPasskeys.Add(new IdentityUserPasskey<Guid>
            {
                UserId = account.Id,
                CredentialId = credential,
                Data = new IdentityPasskeyData { PublicKey = [1], AttestationObject = [2], ClientDataJson = [3], CreatedAt = DateTimeOffset.UtcNow },
            });
            context.Add(application);
            context.Add(authorization);
            context.Add(token);
            context.Add(scope);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        // Read and update.
        await module.InUnitOfWorkAsync(async services =>
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var context = services.GetRequiredService<IdentityStoreDbContext>();
            var storedAccount = await context.Users.SingleAsync(row => row.Id == account.Id, cancellationToken);
            var claim = await context.UserClaims.SingleAsync(row => row.UserId == account.Id, cancellationToken);
            var login = await context.UserLogins.SingleAsync(row => row.UserId == account.Id, cancellationToken);
            var userToken = await context.UserTokens.SingleAsync(row => row.UserId == account.Id, cancellationToken);
            var passkey = await context.UserPasskeys.SingleAsync(row => row.UserId == account.Id, cancellationToken);
            var storedApplication = await context.Set<OpenIddictEntityFrameworkCoreApplication<Guid>>().SingleAsync(row => row.Id == application.Id, cancellationToken);
            var storedAuthorization = await context.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().SingleAsync(row => row.Id == authorization.Id, cancellationToken);
            var storedToken = await context.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().SingleAsync(row => row.Id == token.Id, cancellationToken);
            var storedScope = await context.Set<OpenIddictEntityFrameworkCoreScope<Guid>>().SingleAsync(row => row.Id == scope.Id, cancellationToken);

            storedAccount.Email = "updated@example.invalid";
            claim.ClaimValue = "updated";
            login.ProviderDisplayName = "updated";
            userToken.Value = "updated";
            passkey.Data.Name = "updated";
            storedApplication.DisplayName = "updated";
            storedAuthorization.Status = "revoked";
            storedToken.Status = "revoked";
            storedScope.DisplayName = "updated";
            await context.SaveChangesAsync(cancellationToken);
        });

        // Read the updates, then delete every row.
        await module.InUnitOfWorkAsync(async services =>
        {
            var cancellationToken = TestContext.Current.CancellationToken;
            var context = services.GetRequiredService<IdentityStoreDbContext>();
            Assert.Equal("updated@example.invalid", (await context.Users.SingleAsync(row => row.Id == account.Id, cancellationToken)).Email);
            Assert.Equal("updated", (await context.UserClaims.SingleAsync(row => row.UserId == account.Id, cancellationToken)).ClaimValue);
            Assert.Equal("updated", (await context.UserLogins.SingleAsync(row => row.UserId == account.Id, cancellationToken)).ProviderDisplayName);
            Assert.Equal("updated", (await context.UserTokens.SingleAsync(row => row.UserId == account.Id, cancellationToken)).Value);
            Assert.Equal("updated", (await context.UserPasskeys.SingleAsync(row => row.UserId == account.Id, cancellationToken)).Data.Name);
            Assert.Equal("updated", (await context.Set<OpenIddictEntityFrameworkCoreApplication<Guid>>().SingleAsync(row => row.Id == application.Id, cancellationToken)).DisplayName);
            Assert.Equal("revoked", (await context.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().SingleAsync(row => row.Id == authorization.Id, cancellationToken)).Status);
            Assert.Equal("revoked", (await context.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().SingleAsync(row => row.Id == token.Id, cancellationToken)).Status);
            Assert.Equal("updated", (await context.Set<OpenIddictEntityFrameworkCoreScope<Guid>>().SingleAsync(row => row.Id == scope.Id, cancellationToken)).DisplayName);

            await context.Set<OpenIddictEntityFrameworkCoreToken<Guid>>().Where(row => row.Id == token.Id).ExecuteDeleteAsync(cancellationToken);
            await context.Set<OpenIddictEntityFrameworkCoreAuthorization<Guid>>().Where(row => row.Id == authorization.Id).ExecuteDeleteAsync(cancellationToken);
            await context.Set<OpenIddictEntityFrameworkCoreApplication<Guid>>().Where(row => row.Id == application.Id).ExecuteDeleteAsync(cancellationToken);
            await context.Set<OpenIddictEntityFrameworkCoreScope<Guid>>().Where(row => row.Id == scope.Id).ExecuteDeleteAsync(cancellationToken);
            await context.UserClaims.Where(row => row.UserId == account.Id).ExecuteDeleteAsync(cancellationToken);
            await context.UserLogins.Where(row => row.UserId == account.Id).ExecuteDeleteAsync(cancellationToken);
            await context.UserTokens.Where(row => row.UserId == account.Id).ExecuteDeleteAsync(cancellationToken);
            await context.UserPasskeys.Where(row => row.UserId == account.Id).ExecuteDeleteAsync(cancellationToken);
            Assert.Equal(1, await context.Users.Where(row => row.Id == account.Id).ExecuteDeleteAsync(cancellationToken));
        });

        var remaining = await database.ReadAsSuperuserAsync(
            """
            select (select count(*) from identity.accounts where id = @account)
                 + (select count(*) from identity.account_claims where user_id = @account)
                 + (select count(*) from identity.account_logins where user_id = @account)
                 + (select count(*) from identity.account_tokens where user_id = @account)
                 + (select count(*) from identity.account_passkeys where user_id = @account)
                 + (select count(*) from identity.applications where id = @application)
                 + (select count(*) from identity.authorizations where id = @authorization)
                 + (select count(*) from identity.tokens where id = @token)
                 + (select count(*) from identity.scopes where id = @scope) || ''
            """,
            ("account", account.Id), ("application", application.Id), ("authorization", authorization.Id), ("token", token.Id), ("scope", scope.Id));
        Assert.Equal(["0"], remaining);
    }
}
