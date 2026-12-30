using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SaasBtp.Access.Features.Ports;

namespace SaasBtp.Access.Features.Workspaces.List;

/// <summary>
/// <c>GET /api/v1/workspaces</c>, list the workspaces I can enter (contract.md §2): it calls its
/// handler and answers 200 with them. The host has authenticated the caller before this runs, under
/// its fallback policy: the read accepts a token for its whole lifetime (ADR-ARCH-038 decisions 1
/// and 6).
/// </summary>
/// <remarks>
/// A session that ended since the host authenticated the caller is answered 401 with a bare <c>Bearer</c>
/// challenge. Any other failure is answered 500 with no body (ADR-ARCH-040) and logged once with its class, never
/// a value or an exception message (ADR-ARCH-032 §5). When the permissions alone could not be read, the workspaces are
/// answered 200 without them, and that failure is logged the same way (contract.md BP-006 §2).
/// </remarks>
internal static partial class ListWorkspacesEndpoint
{
    public static IEndpointRouteBuilder MapListWorkspaces(this IEndpointRouteBuilder endpoints)
    {
        // Typed as a route handler, so that its IResult is written to the response.
        var list = (Func<HttpContext, Task<IResult>>)ListAsync;

        endpoints.MapGet("/workspaces", list)
            .WithName("ListWorkspaces")
            .WithTags("Workspaces")
            .Produces<IReadOnlyList<WorkspaceResponse>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status500InternalServerError);

        return endpoints;
    }

    private static async Task<IResult> ListAsync(HttpContext context)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ListWorkspacesEndpoint).FullName!);
        var cancellationToken = context.RequestAborted;

        try
        {
            // Resolved here, so that a host without the module's persistence answers this 500 too.
            var handler = context.RequestServices.GetRequiredService<ListWorkspacesHandler>();
            var listing = await handler.HandleAsync(cancellationToken).ConfigureAwait(false);
            if (listing.PermissionsFailure is { } unread)
            {
                WithoutPermissions(logger, StatusCodes.Status200OK, EndpointFailure.ClassOf(unread));
            }

            return TypedResults.Ok<IReadOnlyList<WorkspaceResponse>>([.. listing.Workspaces.Select(Response)]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client went away: there is no one to answer.
            throw;
        }
        catch (SessionEndedException)
        {
            // Between the host's check of the token and this unit of work's (ADR-ARCH-054 decision 4).
            Refused(logger, StatusCodes.Status401Unauthorized, "session ended");
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return TypedResults.StatusCode(StatusCodes.Status401Unauthorized);
        }
#pragma warning disable CA1031 // Any other failure is answered 500 with no detail (ADR-ARCH-040).
        catch (Exception failure)
#pragma warning restore CA1031
        {
            Failed(logger, StatusCodes.Status500InternalServerError, EndpointFailure.ClassOf(failure));
            return TypedResults.StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    private static WorkspaceResponse Response(ListedWorkspace listed) =>
        new(listed.Workspace.Id, listed.Workspace.Name, listed.Workspace.OrganizationId, listed.Permissions, listed.Workspace.CreatedAt);

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Workspace listing failed, answered {Status}: {Class}")]
    private static partial void Failed(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Workspace listing refused, answered {Status}: {Class}")]
    private static partial void Refused(ILogger logger, int status, string @class);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Workspaces listed without their permissions, answered {Status}: {Class}")]
    private static partial void WithoutPermissions(ILogger logger, int status, string @class);
}
