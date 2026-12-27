using MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

namespace SaasBtp.Api.Authentication;

/// <summary>
/// The host's implementation of the copied provider's session port (ADR-ARCH-035 §8, ADR-ARCH-054 decision
/// 4): the <c>sid</c> of the principal the host authenticated from the validated token, which every unit of
/// work re-checks under its account's shared lock; none without an authenticated principal, so that no
/// transaction starts.
/// </summary>
/// <remarks>A singleton that reads the current request at each call.</remarks>
internal sealed class TokenUnitOfWorkSession(IHttpContextAccessor requests) : IUnitOfWorkSession
{
    public Guid? Current => AccessTokenClaims.SessionOf(requests.HttpContext?.User);
}
