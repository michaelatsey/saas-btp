using Microsoft.AspNetCore.Routing;
using SaasBtp.Identity.Features.CheckPage;
using SaasBtp.Identity.Features.Contacts.AddContact;
using SaasBtp.Identity.Features.Contacts.ChangeContact;
using SaasBtp.Identity.Features.Contacts.RemoveContact;
using SaasBtp.Identity.Features.Contacts.RequestCode;
using SaasBtp.Identity.Features.DeliveryStatuses.Record;
using SaasBtp.Identity.Features.Factor.Change;
using SaasBtp.Identity.Features.Factor.Prove;
using SaasBtp.Identity.Features.Factor.Register;
using SaasBtp.Identity.Features.Means.Read;
using SaasBtp.Identity.Features.Recoveries.Assisted;
using SaasBtp.Identity.Features.Recoveries.Cancel;
using SaasBtp.Identity.Features.Recoveries.Request;
using SaasBtp.Identity.Features.Operator.Read;
using SaasBtp.Identity.Features.OperatorConsole;
using SaasBtp.Identity.Features.PageAssets;
using SaasBtp.Identity.Features.Sessions.EndCurrent;
using SaasBtp.Identity.Features.Sessions.EndOthers;
using SaasBtp.Identity.Features.SignIn.Pages;
using SaasBtp.Identity.Features.SignIn.RequestCode;
using SaasBtp.Identity.Features.SignIn.StopRecovery;
using SaasBtp.Identity.Features.StopPage;

namespace SaasBtp.Identity.Features;

/// <summary>
/// The endpoints of the Identity module's slices, each mapped explicitly, with no scanning
/// (ADR-ARCH-034 decision 2). Their handlers are registered by <see cref="FeatureRegistration"/>.
/// </summary>
internal static class FeatureEndpoint
{
    /// <summary>Maps the slices' endpoints on the route builder of the identity host's major version.</summary>
    public static IEndpointRouteBuilder MapFeatures(this IEndpointRouteBuilder endpoints) =>
        endpoints
            .MapReadOperator()
            .MapRequestSignInCode()
            .MapStopRecoveryAtSignIn()
            .MapReadMeans()
            .MapEndCurrentSession()
            .MapEndOtherSessions()
            .MapRequestContactCode()
            .MapAddContact()
            .MapRemoveContact()
            .MapChangeContact()
            .MapRegisterFactor()
            .MapProveFactor()
            .MapReplaceFactor()
            .MapRemoveFactor()
            .MapRequestRecovery()
            .MapCancelRecovery();

    /// <summary>
    /// Maps the sign-in pages in the pass-through of OpenIddict's authorization endpoint, unversioned, on
    /// the host's root route builder (#318).
    /// </summary>
    public static IEndpointRouteBuilder MapPassThrough(this IEndpointRouteBuilder endpoints) => endpoints.MapSignInPages();

    /// <summary>Maps the Turnstile check page, unversioned, on the host's root route builder (#317).</summary>
    public static IEndpointRouteBuilder MapCheckPage(this IEndpointRouteBuilder endpoints) => endpoints.MapCheck();

    /// <summary>
    /// Maps the operator console's pages and posts, unversioned, on the host's root route builder, absent from
    /// the OpenAPI document (ADR-ARCH-050 decision 2, ADR-ARCH-074).
    /// </summary>
    public static IEndpointRouteBuilder MapOperatorConsole(this IEndpointRouteBuilder endpoints) => endpoints.MapConsole();

    /// <summary>
    /// Maps the providers' delivery status callbacks, unversioned, anonymous and absent from the OpenAPI document, on
    /// the host's root route builder (#265, ADR-ARCH-075).
    /// </summary>
    public static IEndpointRouteBuilder MapDeliveryStatuses(this IEndpointRouteBuilder endpoints) => endpoints.MapRecordDeliveryStatus();

    /// <summary>
    /// Maps the stop page of a pending recovery's notice, its script and its posts, unversioned, anonymous and absent from
    /// the OpenAPI document, on the host's root route builder (#284, ADR-ARCH-080).
    /// </summary>
    public static IEndpointRouteBuilder MapStopPage(this IEndpointRouteBuilder endpoints) => endpoints.MapStop();

    /// <summary>
    /// Maps the page on which an assisted recovery's requester proves the new contact, unversioned, anonymous and absent
    /// from the OpenAPI document, on the host's root route builder (#286, contract.md §3.4).
    /// </summary>
    public static IEndpointRouteBuilder MapAssistedPage(this IEndpointRouteBuilder endpoints) => endpoints.MapAssisted();

    /// <summary>
    /// Maps the stylesheet and the icon of the pages, unversioned, anonymous and absent from the OpenAPI document, on the
    /// host's root route builder (ADR-ARCH-091).
    /// </summary>
    public static IEndpointRouteBuilder MapPageAssets(this IEndpointRouteBuilder endpoints) => endpoints.MapAssets();
}
