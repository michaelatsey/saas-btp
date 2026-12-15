namespace SaasBtp.Identity.Features.Factor.Prove;

/// <summary>
/// The body of <c>POST /api/v1/me/factor/proofs</c> as the OpenAPI document describes it (contract.md §3.2, "Prove
/// the factor"). The endpoint reads <see cref="ReceivedProveFactorRequest"/>.
/// </summary>
/// <param name="Operation">
/// The operation the proof serves: <c>addContact</c>, <c>removeContact</c>, <c>changeContact</c>,
/// <c>replaceFactor</c>, <c>removeFactor</c> or <c>requestRecovery</c>.
/// </param>
/// <param name="Code">One of the factor's codes, 12 digits.</param>
/// <param name="Target">
/// The operation's contact: required for the three contact operations, refused for the two factor operations,
/// optional for a recovery (its new contact).
/// </param>
internal sealed record ProveFactorRequest(string Operation, string Code, string? Target = null);

/// <summary>The body as received.</summary>
/// <param name="Operation">The operation, or null.</param>
/// <param name="Target">The target, or null.</param>
/// <param name="Code">The code, or null.</param>
internal sealed record ReceivedProveFactorRequest(string? Operation, string? Target, string? Code);
