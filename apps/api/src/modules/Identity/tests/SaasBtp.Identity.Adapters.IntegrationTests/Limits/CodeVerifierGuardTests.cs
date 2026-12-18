using System.Reflection;
using SaasBtp.Identity.Features.Codes.Verify;

namespace SaasBtp.Identity.Adapters.IntegrationTests.Limits;

/// <summary>
/// No adapter verifies a contact code outside the limit on code tries per client address (ADR-ARCH-076): none takes
/// the verifier, as no type of the Features but <see cref="CodeTries"/> does (<c>CodeTriesTests</c>).
/// </summary>
public sealed class CodeVerifierGuardTests
{
    [Fact]
    public void NoAdapterTakesTheVerifier()
    {
        var takers = typeof(IdentityModule).Assembly.GetTypes()
            .Where(type => type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(VerifyCodeHandler))));

        Assert.Empty(takers);
    }
}
