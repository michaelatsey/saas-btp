using System.Buffers.Binary;

namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

/// <summary>
/// The key of an account's advisory lock: the one function the API and the Identity module share
/// (ADR-ARCH-054 decision 5). A context registered by
/// <see cref="PostgreSqlEfCoreBuilderExtensions.UsePostgreSQL{TContext}"/> with a
/// <see cref="SessionRecheckOptions"/> takes its shared lock on its subject's key; a recovery's effect
/// takes the exclusive lock on the other account's key with the same function.
/// </summary>
/// <remarks>
/// <para>
/// Added in this repository (ADR-ARCH-035 §8, issue #257). It lives in the provider, which the API
/// host references and the Identity module's adapters reference for their own registration (issue
/// #259), so that neither references the other.
/// </para>
/// <para>
/// The key is the first 8 bytes of the UUID, in the order of its text form (RFC 9562, big-endian;
/// not .NET's mixed-endian <see cref="Guid.ToByteArray()"/> layout), read as a big-endian signed
/// 64-bit integer: the first 16 hexadecimal digits of the UUID's text, as a two's complement
/// <c>bigint</c>. A caller computing it in SQL gets the same value with
/// <c>('x' || left(replace(uuid::text, '-', ''), 16))::bit(64)::bigint</c>. The key is always passed as
/// a parameter, never written in a statement's text (ADR-ARCH-032 §3).
/// </para>
/// <para>
/// Two accounts whose UUIDs share their first 8 bytes share a key: they wait on each other only
/// during a recovery's effect, and correctness does not depend on keys being distinct
/// (ADR-ARCH-054 decision 5).
/// </para>
/// </remarks>
public static class AdvisoryLockKey
{
    /// <summary>Returns the advisory lock key of a UUID.</summary>
    /// <param name="uuid">The account's identifier (<c>sub</c>).</param>
    /// <returns>The key, as a <c>bigint</c> for <c>pg_advisory_xact_lock</c> and its shared form.</returns>
    public static long FromUuid(Guid uuid)
    {
        Span<byte> bytes = stackalloc byte[16];
        if (!uuid.TryWriteBytes(bytes, bigEndian: true, out _))
            throw new InvalidOperationException("A UUID did not fit in 16 bytes."); // unreachable: a Guid is 16 bytes

        return BinaryPrimitives.ReadInt64BigEndian(bytes[..8]);
    }
}
