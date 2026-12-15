using System.Diagnostics.CodeAnalysis;

namespace SaasBtp.Identity.Domain.Factors;

/// <summary>
/// The operations a proof of the stronger factor is granted for (contract.md §3.2, "Prove the factor":
/// <c>operation</c>), each named on the wire as the contract names it.
/// </summary>
public enum FactorOperation
{
    /// <summary><c>addContact</c>: adding a contact, the new contact its target.</summary>
    AddContact = 1,

    /// <summary><c>removeContact</c>: removing a contact, that contact its target.</summary>
    RemoveContact,

    /// <summary><c>changeContact</c>: changing a contact, the new contact its target.</summary>
    ChangeContact,

    /// <summary><c>replaceFactor</c>: replacing the factor; no target.</summary>
    ReplaceFactor,

    /// <summary><c>removeFactor</c>: removing the factor; no target.</summary>
    RemoveFactor,

    /// <summary><c>requestRecovery</c>: a self-service recovery, its new contact the target when it adds one.</summary>
    RequestRecovery,
}

/// <summary>Whether an operation's proof names a target (contract.md §3.2: "the contact, when the operation has one").</summary>
public enum FactorTarget
{
    /// <summary>The operation acts on a contact, which the proof names.</summary>
    Required = 1,

    /// <summary>The operation acts on no contact: the proof names none.</summary>
    None,

    /// <summary>The operation may add a contact (a recovery's new contact): the proof names it when it does.</summary>
    Optional,
}

/// <summary>The wire names of <see cref="FactorOperation"/> and the target each takes.</summary>
public static class FactorOperations
{
    private static readonly (FactorOperation Operation, string Name, FactorTarget Target)[] All =
    [
        (FactorOperation.AddContact, "addContact", FactorTarget.Required),
        (FactorOperation.RemoveContact, "removeContact", FactorTarget.Required),
        (FactorOperation.ChangeContact, "changeContact", FactorTarget.Required),
        (FactorOperation.ReplaceFactor, "replaceFactor", FactorTarget.None),
        (FactorOperation.RemoveFactor, "removeFactor", FactorTarget.None),
        (FactorOperation.RequestRecovery, "requestRecovery", FactorTarget.Optional),
    ];

    /// <summary>The wire names, in the contract's order.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. All.Select(entry => entry.Name)];

    /// <summary>Reads <paramref name="name"/>, compared ordinally: the contract's exact names only.</summary>
    public static bool TryParse([NotNullWhen(true)] string? name, out FactorOperation operation)
    {
        foreach (var entry in All)
        {
            if (string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                operation = entry.Operation;
                return true;
            }
        }

        operation = default;
        return false;
    }

    /// <summary>The wire name of <paramref name="operation"/>.</summary>
    public static string NameOf(FactorOperation operation) => Entry(operation).Name;

    /// <summary>Whether <paramref name="operation"/> names a target.</summary>
    public static FactorTarget TargetOf(FactorOperation operation) => Entry(operation).Target;

    private static (FactorOperation Operation, string Name, FactorTarget Target) Entry(FactorOperation operation)
    {
        foreach (var entry in All)
        {
            if (entry.Operation == operation)
                return entry;
        }

        throw new ArgumentOutOfRangeException(nameof(operation), operation, "Not an operation a factor proof serves.");
    }
}
