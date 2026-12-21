using Microsoft.Extensions.DependencyInjection;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.DeliveryStatuses.Record;
using SaasBtp.Identity.Features.Factor;
using SaasBtp.Identity.Features.Factor.Change;
using SaasBtp.Identity.Features.Factor.Prove;
using SaasBtp.Identity.Features.Factor.Register;
using SaasBtp.Identity.Features.Means.Read;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.Recoveries.Cancel;
using SaasBtp.Identity.Features.Recoveries.Request;
using SaasBtp.Identity.Features.Recoveries.TakeEffect;
using SaasBtp.Identity.Features.Operator.Read;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.OperatorConsole.Disputes;
using SaasBtp.Identity.Features.Sessions.EndCurrent;
using SaasBtp.Identity.Features.Sessions.EndOthers;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.SignIn.RequestCode;
using SaasBtp.Identity.Features.SignIn.StopRecovery;
using SaasBtp.Identity.Features.SignIn.WithCode;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Features;

/// <summary>
/// The handlers of the Identity module's slices, each registered explicitly, with no scanning
/// (ADR-ARCH-034 decision 2). Their endpoints are mapped by <see cref="FeatureEndpoint"/>: only an
/// <c>*Endpoint</c> type of Features depends on ASP.NET Core (ADR-ARCH-034 decision 7). Adding a
/// slice changes these two files and the slice's folder only: a handler that needs no database in
/// <see cref="AddFeatures"/>, one whose ports need it in <see cref="AddPersistedFeatures"/>.
/// </summary>
internal static class FeatureRegistration
{
    /// <summary>
    /// Registers the slices' handlers. <c>IdentityModule</c> calls this with or without a database: the
    /// operator's contact information needs none, and the Turnstile check page's ports are registered in both cases.
    /// </summary>
    public static IServiceCollection AddFeatures(this IServiceCollection services)
    {
        services.AddScoped<ReadOperatorHandler>();
        services.AddScoped<CheckPageHandler>();
        return services;
    }

    /// <summary>
    /// Registers the handlers whose ports need the database. <c>IdentityModule</c> calls this with its
    /// persistence only: without it, such a handler is not registered, and its endpoint answers 500.
    /// </summary>
    public static IServiceCollection AddPersistedFeatures(this IServiceCollection services)
    {
        services.AddScoped<RequestSignInCodeHandler>();
        services.AddScoped<SignInWithCodeHandler>();
        services.AddScoped<StopRecoveryHandler>();
        services.AddScoped<SignInPagesHandler>();
        services.AddScoped<ReadMeansHandler>();
        services.AddScoped<EndCurrentSessionHandler>();
        services.AddScoped<EndOtherSessionsHandler>();
        services.AddScoped<RequestContactCodeHandler>();
        services.AddScoped<AddContactHandler>();
        services.AddScoped<RemoveContactHandler>();
        services.AddScoped<ChangeContactHandler>();
        services.AddScoped<RegisterFactorHandler>();
        services.AddScoped<ProveFactorHandler>();
        services.AddScoped<ChangeFactorHandler>();
        services.AddScoped<RequestRecoveryHandler>();
        services.AddScoped<CancelRecoveryHandler>();
        services.AddScoped<TakeRecoveryEffectHandler>();
        services.AddScoped<RequestAssistedRecoveryHandler>();
        services.AddScoped<RecordDisputeHandler>();
        services.AddScoped<ConfirmAssistedRequestHandler>();
        services.AddScoped<StopNotices>();
        services.AddScoped<RequestStopCodeHandler>();
        services.AddScoped<StopFromNoticeHandler>();
        services.AddScoped<FactorProofs>();
        services.AddScoped<ConsoleHandler>();
        services.AddScoped<RecordDeliveryStatusHandler>();
        return services;
    }
}
