using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class ApplicationEndpoints
{
    private sealed record GameActionRequest(string? GameId);

    public static void MapApplicationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/applications");

        group.MapPost("", async (ApplicationCreateRequest request, ApplicationService service, CancellationToken cancellationToken) =>
        {
            var application = await service.CreateAsync(request, cancellationToken);
            return Results.Created($"/api/applications/{application.Id}", application);
        });

        group.MapGet("", async (string? gameId, ApplicationService service, CancellationToken cancellationToken) =>
        {
            var result = await service.ListAsync(gameId ?? string.Empty, cancellationToken: cancellationToken);
            return Results.Ok(result);
        });

        group.MapGet("/{id}", async (string id, string? gameId, ApplicationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(id, gameId, cancellationToken)));

        group.MapPatch("/{id}", async (string id, ApplicationUpdateRequest request, ApplicationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.UpdateAsync(id, request, cancellationToken)));

        group.MapPost("/{id}/cancel", async (string id, HttpContext http, ApplicationService service) =>
        {
            var body = await BodyReader.ReadAsync<GameActionRequest>(http);
            var gameId = body?.GameId ?? http.Request.Query["gameId"].ToString();
            return Results.Ok(await service.CancelAsync(id, gameId, http.RequestAborted));
        });

        group.MapPost("/{id}/change", async (string id, ChangeCreateRequest request, ApplicationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.RequestChangeAsync(id, request, cancellationToken)));

        group.MapPost("/{id}/terminate", async (string id, TerminationCreateRequest request, ApplicationService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.RequestTerminationAsync(id, request, cancellationToken)));
    }
}
