using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;

namespace Logistics.Api.Endpoints;

public static class AdminAuthEndpoints
{
    public static void MapAdminAuthEndpoints(this WebApplication app)
    {
        app.MapPost("/api/admin/login", async (AdminLoginRequest request, HttpContext http, AdminAuthService auth) =>
        {
            var username = Validation.Required(request.Username, "username");
            var password = Validation.Required(request.Password, "password");
            var result = await auth.LoginAsync(username, password, http);
            if (result is null)
                throw new ApiException(401, "invalid_credentials", "用户名或密码不正确。");
            return Results.Ok(result);
        });

        app.MapPost("/api/admin/logout", async (HttpContext http, AdminAuthService auth) =>
        {
            await auth.LogoutAsync(http);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/admin/me", async (HttpContext http, AdminAuthService auth) =>
        {
            var identity = await auth.RequireAsync(http, requireCsrf: false);
            return Results.Ok(new
            {
                username = identity.Username,
                csrfToken = identity.CsrfToken,
                expiresAt = identity.ExpiresAt,
                role = "admin"
            });
        });
    }
}
