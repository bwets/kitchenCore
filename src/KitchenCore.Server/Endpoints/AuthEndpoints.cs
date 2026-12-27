using KitchenCore.Core.Config;
using KitchenCore.Server.Auth;
using KitchenCore.Shared;

namespace KitchenCore.Server.Endpoints;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");

        // Who am I? Always answers, even for an unknown device: the client needs
        // to know it is unregistered in order to show the request screen.
        auth.MapGet("/me", (DeviceContext devices, DeviceStore store) => Results.Ok(new
        {
            identity = devices.Current,
            needsBootstrap = store.NeedsBootstrap(),
        }));

        // Anyone may ask. Asking grants nothing until an admin approves it.
        auth.MapPost("/request", async (DeviceStore store, AccessRequest request, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return Results.BadRequest(new { error = "A name is required." });
            }

            return Results.Ok(await store.RegisterAsync(request, cancellationToken));
        });

        // Who uses this device, said by the device itself -- once. A device that
        // has a person already is refused (409): from then on it is the admin's.
        auth.MapPut("/me/person", async (
            DeviceStore store,
            DevicePersonClaim claim,
            HttpContext http,
            CancellationToken cancellationToken) =>
            await store.ClaimPersonAsync(http.Request.Headers[DeviceContext.HeaderName].FirstOrDefault(), claim.Person, cancellationToken) switch
            {
                PersonClaimResult.Set => Results.Ok(),
                PersonClaimResult.AlreadySet => Results.Problem(
                    title: "This device already says who uses it; only an admin can change it.",
                    statusCode: StatusCodes.Status409Conflict),
                PersonClaimResult.Invalid => Results.BadRequest(new { error = "'person' must be one of the configured people, or 'anonymous'." }),
                _ => Results.NotFound(),
            }).RequireRole(Section.Menu, SectionRole.Viewer);

        var admin = app.MapGroup("/api/admin/devices").RequireAdmin();

        admin.MapGet("/", (DeviceStore store) => Results.Ok(store.List()));

        admin.MapPatch("/{id}", async (
            DeviceStore store,
            AppConfigLoader config,
            string id,
            DeviceUpdate update,
            CancellationToken cancellationToken) =>
        {
            if (update.Person is { } person && !DevicePersons.TryNormalize(config.Current.People, person, out _))
            {
                return Results.BadRequest(new { error = "'person' must be one of the configured people, 'anonymous', or empty to clear it." });
            }

            return await store.UpdateAsync(id, update, cancellationToken)
                ? Results.Ok()
                : Results.NotFound();
        });

        admin.MapDelete("/{id}", async (DeviceStore store, string id, CancellationToken cancellationToken) =>
            await store.RevokeAsync(id, cancellationToken)
                ? Results.Ok()
                : Results.NotFound());

        return app;
    }
}
