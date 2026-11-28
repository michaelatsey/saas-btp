using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace SaasBtp.Identity.Adapters.IntegrationTests;

/// <summary>A column: its table, name, store type and nullability.</summary>
internal sealed record StoreColumn(string Table, string Name, string Type, bool Nullable);

/// <summary>A primary key, a unique key or an index: columns in key order, whether it is unique, and the predicate of a partial index.</summary>
internal sealed record StoreKey(string Table, string Name, string Columns, bool Unique = true, string? Filter = null);

/// <summary>A foreign key: dependent columns, the principal table and columns in key order, and its delete action.</summary>
internal sealed record StoreForeignKey(string Table, string Name, string Columns, string PrincipalTable, string PrincipalColumns, string OnDelete);

/// <summary>
/// The tables, columns, keys and indexes of the <c>identity</c> schema in one shape, read either from
/// the catalogue of the migrated database or from the relational model EF Core derives from the
/// Identity context, so that the two can be compared (ADR-ARCH-033 §3, ADR-ARCH-053 decision 2).
/// </summary>
/// <remarks>
/// The model side is EF Core's relational model, its tables and columns as EF Core would create them:
/// an owned type stored as JSON, the passkey's data, appears there as its owner's one container column,
/// and the property names inside the document are not columns. Unlike the Access module's comparison,
/// no key is admitted as left out of the model, every index is compared (the libraries' own and EF
/// Core's foreign-key indexes), and each foreign key's delete action is compared, since the scripts
/// reproduce the libraries' tables exactly (ADR-ARCH-053, Consequences).
/// </remarks>
internal sealed record StoreSchema(
    IReadOnlyList<string> Tables,
    IReadOnlyList<StoreColumn> Columns,
    IReadOnlyList<StoreKey> PrimaryKeys,
    IReadOnlyList<StoreKey> Indexes,
    IReadOnlyList<StoreForeignKey> ForeignKeys)
{
    public const string Schema = "identity";

    /// <summary>Reads the <c>identity</c> schema from the catalogue; system columns (attnum &lt;= 0) are outside it.</summary>
    public static async Task<StoreSchema> ReadAsync(string connectionString)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var tables = await RowsAsync(connection, """
            select c.relname
            from pg_class c
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'identity' and c.relkind in ('r', 'p')
            order by c.relname
            """, reader => reader.GetString(0));

        var columns = await RowsAsync(connection, """
            select c.relname, a.attname, format_type(a.atttypid, a.atttypmod), not a.attnotnull
            from pg_attribute a
            join pg_class c on c.oid = a.attrelid
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'identity' and c.relkind in ('r', 'p') and a.attnum > 0 and not a.attisdropped
            order by c.relname, a.attnum
            """, reader => new StoreColumn(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));

        var primaryKeys = await RowsAsync(connection, """
            select c.relname, k.conname,
                   (select string_agg(a.attname, ',' order by u.ord)
                    from unnest(k.conkey) with ordinality u(attnum, ord)
                    join pg_attribute a on a.attrelid = k.conrelid and a.attnum = u.attnum)
            from pg_constraint k
            join pg_class c on c.oid = k.conrelid
            join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'identity' and k.contype = 'p'
            order by c.relname
            """, reader => new StoreKey(reader.GetString(0), reader.GetString(1), reader.GetString(2)));

        // Every index but those of the primary keys: unique constraints and indexes alike, a unique
        // constraint being backed by its index.
        var indexes = await RowsAsync(connection, """
            select t.relname, i.relname,
                   (select string_agg(a.attname, ',' order by u.ord)
                    from unnest(x.indkey::int2[]) with ordinality u(attnum, ord)
                    join pg_attribute a on a.attrelid = x.indrelid and a.attnum = u.attnum),
                   x.indisunique,
                   pg_get_expr(x.indpred, x.indrelid)
            from pg_index x
            join pg_class i on i.oid = x.indexrelid
            join pg_class t on t.oid = x.indrelid
            join pg_namespace n on n.oid = t.relnamespace
            where n.nspname = 'identity' and not x.indisprimary
            order by t.relname, i.relname
            """, reader => new StoreKey(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.IsDBNull(4) ? null : reader.GetString(4)));

        var foreignKeys = await RowsAsync(connection, """
            select c.relname, k.conname,
                   (select string_agg(a.attname, ',' order by u.ord)
                    from unnest(k.conkey) with ordinality u(attnum, ord)
                    join pg_attribute a on a.attrelid = k.conrelid and a.attnum = u.attnum),
                   r.relname,
                   (select string_agg(a.attname, ',' order by u.ord)
                    from unnest(k.confkey) with ordinality u(attnum, ord)
                    join pg_attribute a on a.attrelid = k.confrelid and a.attnum = u.attnum),
                   case k.confdeltype when 'a' then 'no action' when 'r' then 'restrict' when 'c' then 'cascade'
                                      when 'n' then 'set null' when 'd' then 'set default' end
            from pg_constraint k
            join pg_class c on c.oid = k.conrelid
            join pg_namespace n on n.oid = c.relnamespace
            join pg_class r on r.oid = k.confrelid
            where n.nspname = 'identity' and k.contype = 'f'
            order by c.relname, k.conname
            """, reader => new StoreForeignKey(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));

        return new StoreSchema(tables, columns, primaryKeys, indexes, foreignKeys);
    }

    /// <summary>What the context's relational model maps, in the same shape; also returns each entity's schema.</summary>
    public static (StoreSchema Mapped, IReadOnlyList<(string Entity, string? Schema)> Schemas) FromModel(IModel model)
    {
        var relational = model.GetRelationalModel();
        var tables = new List<string>();
        var columns = new List<StoreColumn>();
        var primaryKeys = new List<StoreKey>();
        var indexes = new List<StoreKey>();
        var foreignKeys = new List<StoreForeignKey>();

        foreach (var table in relational.Tables)
        {
            tables.Add(table.Name);
            columns.AddRange(table.Columns.Select(column => new StoreColumn(table.Name, column.Name, column.StoreType, column.IsNullable)));

            if (table.PrimaryKey is { } primaryKey)
            {
                primaryKeys.Add(new StoreKey(table.Name, primaryKey.Name, Names(primaryKey.Columns)));
            }

            indexes.AddRange(table.UniqueConstraints.Where(key => !key.GetIsPrimaryKey())
                .Select(key => new StoreKey(table.Name, key.Name, Names(key.Columns))));
            indexes.AddRange(table.Indexes
                .Select(index => new StoreKey(table.Name, index.Name, Names(index.Columns), index.IsUnique, index.Filter)));

            foreignKeys.AddRange(table.ForeignKeyConstraints.Select(key => new StoreForeignKey(
                table.Name,
                key.Name,
                Names(key.Columns),
                key.PrincipalTable.Name,
                Names(key.PrincipalColumns),
                key.OnDeleteAction switch
                {
                    ReferentialAction.NoAction => "no action",
                    ReferentialAction.Restrict => "restrict",
                    ReferentialAction.Cascade => "cascade",
                    ReferentialAction.SetNull => "set null",
                    ReferentialAction.SetDefault => "set default",
                    _ => key.OnDeleteAction.ToString(),
                })));
        }

        var schemas = model.GetEntityTypes().Select(entity => (entity.ClrType.Name, entity.GetSchema())).ToList();

        return (new StoreSchema(tables, columns, primaryKeys, indexes, foreignKeys), schemas);
    }

    /// <summary>
    /// Every difference between what <paramref name="mapped"/> maps and what <paramref name="database"/>
    /// holds: tables, columns, store types, nullability, primary keys, indexes and foreign keys, both ways.
    /// </summary>
    public static IReadOnlyList<string> Differences(StoreSchema mapped, StoreSchema database)
    {
        var differences = new List<string>();

        differences.AddRange(database.Tables.Except(mapped.Tables, StringComparer.Ordinal)
            .Select(table => $"table {table} is in the database and mapped by no entity"));

        foreach (var table in mapped.Tables)
        {
            if (!database.Tables.Contains(table, StringComparer.Ordinal))
            {
                differences.Add($"table {table} is mapped and absent from the database");
                continue;
            }

            foreach (var column in mapped.Columns.Where(column => column.Table == table))
            {
                var stored = database.Columns.SingleOrDefault(other => other.Table == table && other.Name == column.Name);
                if (stored is null)
                {
                    differences.Add($"column {table}.{column.Name} is mapped and absent from the database");
                }
                else if (stored.Type != column.Type || stored.Nullable != column.Nullable)
                {
                    differences.Add($"column {table}.{column.Name} is mapped as {Describe(column)} and stored as {Describe(stored)}");
                }
            }

            differences.AddRange(database.Columns
                .Where(column => column.Table == table && !mapped.Columns.Any(other => other.Table == table && other.Name == column.Name))
                .Select(column => $"column {table}.{column.Name} ({Describe(column)}) is in the database and not mapped"));

            var primaryKey = mapped.PrimaryKeys.SingleOrDefault(key => key.Table == table);
            var storedPrimaryKey = database.PrimaryKeys.SingleOrDefault(key => key.Table == table);
            if (primaryKey != storedPrimaryKey)
            {
                differences.Add($"the primary key of {table} is mapped as {primaryKey} and stored as {storedPrimaryKey}");
            }

            Compare(table, mapped.Indexes, database.Indexes, key => (key.Table, key.Name), Same, "index", differences);
            Compare(table, mapped.ForeignKeys, database.ForeignKeys, key => (key.Table, key.Name), (left, right) => left == right, "foreign key", differences);
        }

        return differences;
    }

    private static void Compare<T>(
        string table,
        IReadOnlyList<T> mapped,
        IReadOnlyList<T> database,
        Func<T, (string Table, string Name)> of,
        Func<T, T, bool> same,
        string kind,
        List<string> differences)
    {
        foreach (var key in mapped.Where(key => of(key).Table == table))
        {
            var stored = database.SingleOrDefault(other => of(other) == of(key));
            if (stored is null)
            {
                differences.Add($"{kind} {of(key).Name} is mapped as {key} and absent from the database");
            }
            else if (!same(key, stored))
            {
                differences.Add($"{kind} {of(key).Name} is mapped as {key} and stored as {stored}");
            }
        }

        differences.AddRange(database
            .Where(key => of(key).Table == table && !mapped.Any(other => of(other) == of(key)))
            .Select(key => $"{kind} {of(key).Name} ({key}) is in the database and not mapped"));
    }

    private static bool Same(StoreKey mapped, StoreKey stored) =>
        mapped.Table == stored.Table
        && mapped.Name == stored.Name
        && mapped.Columns == stored.Columns
        && mapped.Unique == stored.Unique
        && Normalize(mapped.Filter) == Normalize(stored.Filter);

    // pg_get_expr returns "(name IS NULL)" for the model's "name is null".
    private static string? Normalize(string? filter)
    {
        if (filter is null)
        {
            return null;
        }

        var normalized = Regex.Replace(filter, @"\s+", string.Empty).ToLowerInvariant();
        while (normalized.Length >= 2 && normalized[0] == '(' && normalized[^1] == ')')
        {
            normalized = normalized[1..^1];
        }

        return normalized;
    }

    private static string Names(IEnumerable<IColumn> columns) => string.Join(',', columns.Select(column => column.Name));

    private static string Describe(StoreColumn column) => $"{column.Type} {(column.Nullable ? "null" : "not null")}";

    private static async Task<List<T>> RowsAsync<T>(NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> read)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(read(reader));
        }

        return rows;
    }
}
