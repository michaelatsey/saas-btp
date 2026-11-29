using MicroKit.Domain.Rules;

namespace SaasBtp.Identity.Domain.Codes;

/// <summary>A code is sent only when no limit refuses it (ADR-ARCH-046 decision 4, ADR-ARCH-047 decision 1).</summary>
internal sealed class CodeMayBeSentRule(CodeRefusal? refusal) : BusinessRule
{
    public override string Code => "IDENTITY.CODE.REFUSED";

    public override string Message => $"No code may be sent now: {refusal?.Reason} until {refusal?.RetryAt:O}.";

    public override bool IsBroken() => refusal is not null;
}

/// <summary>Only the live code, unused, unexpired and the contact not locked, is used (contract.md §3.1).</summary>
internal sealed class LiveCodeMayBeUsedRule(bool usable) : BusinessRule
{
    public override string Code => "IDENTITY.CODE.NOT_USABLE";

    public override string Message => "Only the live code, unused, unexpired and the contact not locked, may be used.";

    public override bool IsBroken() => !usable;
}
