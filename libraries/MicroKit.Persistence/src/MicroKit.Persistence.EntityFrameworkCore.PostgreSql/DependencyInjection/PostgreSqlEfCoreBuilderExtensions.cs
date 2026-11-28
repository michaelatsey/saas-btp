using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace MicroKit.Persistence.EntityFrameworkCore.PostgreSql;

/// <summary>
/// PostgreSQL (Npgsql) provider extension for <see cref="EfCoreBuilder"/>.
/// </summary>
public static partial class PostgreSqlEfCoreBuilderExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TContext"/> as a scoped <see cref="DbContext"/>, with
    /// <c>UseMicroKitPersistence(<see cref="PostgreSqlFailureClassifier"/>)</c>, using the
    /// Npgsql provider with the given <paramref name="connectionString"/>, leased from a context pool
    /// when <see cref="ProviderOptions.PoolSize"/> is set.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every context registered here refuses commands outside a transaction, and every transaction it
    /// begins sets its subject first (ADR-ARCH-033 §4; added in this repository, ADR-ARCH-035 §8):
    /// </para>
    /// <list type="bullet">
    ///   <item>EF Core's automatic transactions are disabled, so that <c>SaveChanges</c> never begins one;</item>
    ///   <item>each transaction, once started, first sends
    ///   <c>select set_config('app.user_id', @subject, true)</c> with the subject of
    ///   <see cref="IUnitOfWorkSubject"/>; a transaction started without one fails with an error;</item>
    ///   <item>a command sent outside a transaction is refused with an error, before it reaches the database;</item>
    ///   <item>a transaction passed with <c>Database.UseTransaction</c>, which the context did not begin and
    ///   which has no subject, is refused with an error as soon as it is used.</item>
    /// </list>
    /// <para>
    /// The unit of work runs every command in the one transaction it opened, and refuses a transaction
    /// it did not open (<c>EfUnitOfWork</c>, issue #212). <c>CommitAsync</c> and <c>TryCommitAsync</c>
    /// called outside <c>ExecuteAsync</c> flush outside a transaction, so the save is refused: they fail
    /// with a <c>PersistenceException</c> whose inner exceptions hold the refusal.
    /// </para>
    /// <para>
    /// <see cref="IUnitOfWorkSubject"/> is resolved from the scope that resolves the context, or, with
    /// <see cref="ProviderOptions.PoolSize"/> set, once from the root provider: it must then be registered as a singleton.
    /// </para>
    /// <para>
    /// With <paramref name="sessionRecheck"/> set (issue #257, ADR-ARCH-054 decision 4), each transaction,
    /// right after the subject statement and before any statement of the module, takes
    /// <c>pg_advisory_xact_lock_shared</c> on <see cref="AdvisoryLockKey.FromUuid"/> of the subject, then
    /// runs <see cref="SessionRecheckOptions.CheckSql"/> with the session of <see cref="IUnitOfWorkSession"/>;
    /// a check answering false rolls the transaction back and fails its start with
    /// <see cref="UnitOfWorkSessionEndedException"/>, which the host answers 401. The session port is
    /// resolved as the subject port is, with the same singleton rule when pooled. Without it, nothing of
    /// this runs and <see cref="IUnitOfWorkSession"/> is never resolved.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContext">The application <see cref="DbContext"/> type.</typeparam>
    /// <param name="builder">The EF Core builder.</param>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="npgsqlOptions">
    ///   Optional delegate to further configure Npgsql-specific options such as command timeout or
    ///   schema name. It runs after <paramref name="options"/> is applied, so it can override it.
    /// </param>
    /// <param name="options">
    ///   Opt-in transient-failure retry and context pooling; both are off when <see langword="null"/>.
    /// </param>
    /// <param name="sessionRecheck">
    ///   Opt-in shared advisory lock on the subject's key and session re-check in every transaction,
    ///   right after the subject statement (ADR-ARCH-054 decision 4); off when <see langword="null"/>,
    ///   and the registration is then as without this parameter.
    /// </param>
    /// <returns><paramref name="builder"/> for fluent chaining.</returns>
    /// <exception cref="InvalidOperationException">
    ///   When the first context is resolved: <see cref="ProviderOptions.PoolSize"/> is set and
    ///   <see cref="IUnitOfWorkSubject"/> is registered with a lifetime other than singleton, or
    ///   <paramref name="sessionRecheck"/> is set and <see cref="IUnitOfWorkSession"/> is.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///   <paramref name="connectionString"/> is empty or white space; or <paramref name="sessionRecheck"/>
    ///   is set and its <see cref="SessionRecheckOptions.CheckSql"/> is empty or white space, or does not use the
    ///   parameter <c>@session</c>; or
    ///   <see cref="ProviderOptions.PoolSize"/> is set and <typeparamref name="TContext"/>'s only public
    ///   constructor does not take just <c>DbContextOptions</c> or <c>DbContextOptions&lt;TContext&gt;</c>.
    /// </exception>
    public static EfCoreBuilder UsePostgreSQL<TContext>(
        this EfCoreBuilder builder,
        string connectionString,
        Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptions = null,
        ProviderOptions? options = null,
        SessionRecheckOptions? sessionRecheck = null)
        where TContext : DbContext =>
        Register<TContext>(builder, connectionString, npgsqlOptions, options, withSubject: true, sessionRecheck);

    /// <summary>
    /// Registers <typeparamref name="TContext"/> as <see cref="UsePostgreSQL{TContext}"/> does, for a
    /// context whose transactions carry no subject: the identity host's (ADR-ARCH-053 decision 4).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every context registered here keeps the transaction rules of ADR-ARCH-033 §4 except the
    /// subject (added in this repository, ADR-ARCH-035 §8, issue #256):
    /// </para>
    /// <list type="bullet">
    ///   <item>EF Core's automatic transactions are disabled, so that <c>SaveChanges</c> never begins one;</item>
    ///   <item>a command sent outside a transaction is refused with an error, before it reaches the database;</item>
    ///   <item>a transaction passed with <c>Database.UseTransaction</c>, which the context did not begin, is
    ///   refused with an error as soon as it is used;</item>
    ///   <item>no subject is set: no transaction sends <c>set_config('app.user_id', ...)</c>, and
    ///   <see cref="IUnitOfWorkSubject"/> is never resolved, so none needs to be registered, and with
    ///   <see cref="ProviderOptions.PoolSize"/> set its lifetime is not checked.</item>
    /// </list>
    /// <para>
    /// The unit of work runs every command in the one transaction it opened, and refuses a transaction
    /// it did not open when it is called inside one (<c>EfUnitOfWork</c>, issue #212), as on a context
    /// registered by <see cref="UsePostgreSQL{TContext}"/>. As there, a transaction begun directly on
    /// the context, outside any unit of work, is not refused. <c>CommitAsync</c> and
    /// <c>TryCommitAsync</c> called outside <c>ExecuteAsync</c> flush outside a transaction, so the save
    /// is refused.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContext">The application <see cref="DbContext"/> type.</typeparam>
    /// <param name="builder">The EF Core builder.</param>
    /// <param name="connectionString">The PostgreSQL connection string.</param>
    /// <param name="npgsqlOptions">
    ///   Optional delegate to further configure Npgsql-specific options such as command timeout or
    ///   schema name. It runs after <paramref name="options"/> is applied, so it can override it.
    /// </param>
    /// <param name="options">
    ///   Opt-in transient-failure retry and context pooling; both are off when <see langword="null"/>.
    /// </param>
    /// <returns><paramref name="builder"/> for fluent chaining.</returns>
    /// <exception cref="ArgumentException">
    ///   <paramref name="connectionString"/> is empty or white space; or
    ///   <see cref="ProviderOptions.PoolSize"/> is set and <typeparamref name="TContext"/>'s only public
    ///   constructor does not take just <c>DbContextOptions</c> or <c>DbContextOptions&lt;TContext&gt;</c>.
    /// </exception>
    public static EfCoreBuilder UsePostgreSQLWithoutSubject<TContext>(
        this EfCoreBuilder builder,
        string connectionString,
        Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptions = null,
        ProviderOptions? options = null)
        where TContext : DbContext =>
        Register<TContext>(builder, connectionString, npgsqlOptions, options, withSubject: false, sessionRecheck: null);

    // The one registration behind both methods. With a subject: the four interceptors of issues
    // #211 and #212, in that order, and the pooled check of a singleton subject port. Without: the
    // same minus SubjectTransactionInterceptor, the subject port never resolved nor checked, and the
    // refusals' messages naming no subject (ADR-ARCH-053 decision 4, issue #256). With a session
    // re-check (subject only): the subject interceptor also takes the shared lock and re-checks the
    // session, the session port is resolved as the subject port is, and checked alike when pooled
    // (ADR-ARCH-054 decision 4, issue #257).
    private static EfCoreBuilder Register<TContext>(
        EfCoreBuilder builder,
        string connectionString,
        Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptions,
        ProviderOptions? options,
        bool withSubject,
        SessionRecheckOptions? sessionRecheck)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        if (sessionRecheck is not null)
            EnsureCheckTakesTheSession(sessionRecheck, nameof(sessionRecheck));

        var retry = options?.Retry;
        void Configure(IServiceProvider services, DbContextOptionsBuilder opts)
        {
            opts.UseNpgsql(connectionString, npgsql =>
                {
                    if (retry is not null)
                        npgsql.EnableRetryOnFailure(retry.MaxRetryCount, retry.MaxRetryDelay, errorCodesToAdd: null);
                    npgsqlOptions?.Invoke(npgsql);
                })
                .UseMicroKitPersistence(PostgreSqlFailureClassifier.Instance);

            if (withSubject)
            {
                opts.AddInterceptors(
                    NoAutomaticTransactionInterceptor.Instance,
                    sessionRecheck is null
                        ? new SubjectTransactionInterceptor(services.GetService<IUnitOfWorkSubject>())
                        : new SubjectTransactionInterceptor(
                            services.GetService<IUnitOfWorkSubject>(),
                            sessionRecheck,
                            services.GetService<IUnitOfWorkSession>()),
                    UsedTransactionInterceptor.WithSubject,
                    TransactionRequiredCommandInterceptor.WithSubject);
            }
            else
            {
                opts.AddInterceptors(
                    NoAutomaticTransactionInterceptor.Instance,
                    UsedTransactionInterceptor.WithoutSubject,
                    TransactionRequiredCommandInterceptor.WithoutSubject);
            }
        }

        if (options?.PoolSize is { } poolSize)
        {
            EnsurePoolable<TContext>(nameof(options));
            var registrations = builder.Services;
            builder.Services.AddDbContextPool<TContext>(
                (root, opts) =>
                {
                    if (withSubject)
                        EnsureSingletonPort<IUnitOfWorkSubject>(registrations, "subject");
                    if (sessionRecheck is not null)
                        EnsureSingletonPort<IUnitOfWorkSession>(registrations, "session");
                    Configure(root, opts);
                },
                poolSize);
        }
        else
        {
            // Options per scope (AddDbContext's default): the subject port comes from the scope.
            builder.Services.AddDbContext<TContext>(Configure);
        }

        return builder;
    }

    // The check must take the session as its parameter: a statement without @session would answer
    // for no session in particular, and pass ended ones (issue #257). A guard against a statement
    // that omits the parameter, matched on the text only: it does not tell a parameter from the same
    // text in a comment or a string literal, so it does not prove the statement uses the session.
    private static void EnsureCheckTakesTheSession(SessionRecheckOptions recheck, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recheck.CheckSql, paramName);
        if (!SessionParameter().IsMatch(recheck.CheckSql))
        {
            throw new ArgumentException(
                $"SessionRecheckOptions.CheckSql does not take the session: it must use the parameter "
                + $"@{SessionRecheckOptions.SessionParameterName}, which the provider sets from IUnitOfWorkSession "
                + "(ADR-ARCH-054 decision 4).",
                paramName);
        }
    }

    [GeneratedRegex("@" + SessionRecheckOptions.SessionParameterName + "(?![A-Za-z0-9_])", RegexOptions.CultureInvariant)]
    private static partial Regex SessionParameter();

    // With PoolSize set, the pool's options are built once, from the root provider, and its
    // interceptors serve every lease: a scoped or transient subject (or session) port resolved
    // there would be one captured instance giving every lease's transactions the same subject (or
    // session). Read when the options are first built, so that a port registered after
    // UsePostgreSQL is checked too. Added in this repository (ADR-ARCH-035 §8); the session port
    // by issue #257, with the same message for the subject port as before.
    private static void EnsureSingletonPort<TPort>(IServiceCollection services, string what)
    {
        var port = services.LastOrDefault(d => d.ServiceType == typeof(TPort) && !d.IsKeyedService);
        if (port is not null && port.Lifetime != ServiceLifetime.Singleton)
        {
            throw new InvalidOperationException(
                $"{typeof(TPort).Name} is registered as {port.Lifetime}, and the context is pooled (PoolSize set): "
                + $"a pooled context resolves the {what} port once from the root provider and shares it with every lease. "
                + $"Register {typeof(TPort).Name} as a singleton that reads the current unit of work at each call, "
                + "or remove PoolSize.");
        }
    }

    // With PoolSize set, refuse a context EF Core would pool unsafely. Kept private to each provider
    // package: a shared internal API would bind two separately versioned packages.
    private static void EnsurePoolable<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TContext>(
        string paramName)
        where TContext : DbContext
    {
        if (typeof(TContext).GetConstructors() is [var only]
            && only.GetParameters() is [var parameter]
            && (parameter.ParameterType == typeof(DbContextOptions)
                || parameter.ParameterType == typeof(DbContextOptions<TContext>)))
        {
            return;
        }

        throw new ArgumentException(
            $"'{typeof(TContext).Name}' cannot be pooled: with PoolSize set, its only public constructor must take "
            + $"just DbContextOptions or DbContextOptions<{typeof(TContext).Name}>. A pooled context's "
            + "constructor-injected scoped services are resolved once from the root provider and shared by every "
            + "lease, so tenant-aware contexts such as MultitenantDbContext must not be pooled. Remove PoolSize, or "
            + "give the context a single options-only constructor.",
            paramName);
    }
}
