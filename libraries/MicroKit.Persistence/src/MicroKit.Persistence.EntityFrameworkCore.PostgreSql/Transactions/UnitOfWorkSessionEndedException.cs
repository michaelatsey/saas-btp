namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

/// <summary>
/// The refusal of a transaction whose session check answered that the session is not active: the
/// transaction was rolled back before any statement of the module ran, so nothing of the unit of work
/// was written. The host answers it 401 (ADR-ARCH-054 decision 4).
/// </summary>
/// <remarks>
/// Added in this repository (ADR-ARCH-035 §8, issue #257). It is not a database error: the unit of
/// work does not wrap it in a <c>PersistenceException</c>, and a retrying execution strategy does not
/// retry it.
/// </remarks>
public sealed class UnitOfWorkSessionEndedException : Exception
{
    private const string DefaultMessage =
        "The session of the unit of work is no longer active: its transaction was rolled back before any "
        + "statement of the module ran (ADR-ARCH-054 decision 4).";

    /// <summary>Initializes a new instance with the default message.</summary>
    public UnitOfWorkSessionEndedException()
        : base(DefaultMessage)
    {
    }

    /// <summary>Initializes a new instance with a message.</summary>
    /// <param name="message">The message.</param>
    public UnitOfWorkSessionEndedException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance with a message and the exception that caused it.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The exception that caused it.</param>
    public UnitOfWorkSessionEndedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
