using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;

namespace Logistics.Api.Services;

public sealed record AdminIdentity(
    string SessionId,
    string UserId,
    string Username,
    string CsrfToken,
    DateTimeOffset ExpiresAt);

public sealed class AdminAuthService
{
    public const string CookieName = "admin_session";
    private static readonly PasswordHasher<string> PasswordHasher = new();
    private readonly Db _db;

    public AdminAuthService(Db db)
    {
        _db = db;
    }

    public async Task<AdminLoginResponse?> LoginAsync(string username, string password, HttpContext httpContext)
    {
        await using var connection = await _db.OpenAsync(httpContext.RequestAborted);
        await using var command = DbUtil.Command(connection,
            "SELECT id, username, password_hash FROM admin_users WHERE username=$username",
            null, ("$username", username));
        await using var reader = await command.ExecuteReaderAsync(httpContext.RequestAborted);
        if (!await reader.ReadAsync(httpContext.RequestAborted)) return null;

        var userId = reader.GetString(0);
        var actualUsername = reader.GetString(1);
        var storedHash = reader.GetString(2);
        var verification = PasswordHasher.VerifyHashedPassword(actualUsername, storedHash, password);
        if (verification == PasswordVerificationResult.Failed) return null;

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            var newHash = PasswordHasher.HashPassword(actualUsername, password);
            await reader.DisposeAsync();
            await DbUtil.ExecuteAsync(connection,
                "UPDATE admin_users SET password_hash=$hash WHERE id=$id", null,
                ("$hash", newHash), ("$id", userId));
        }
        else
        {
            await reader.DisposeAsync();
        }

        var sessionId = Ids.New("SESS");
        var token = Hashing.RandomToken();
        var csrf = Hashing.RandomToken(24);
        var hours = 12;
        if (int.TryParse(Environment.GetEnvironmentVariable("ADMIN_SESSION_HOURS"), out var configuredHours) && configuredHours > 0)
            hours = configuredHours;
        var expiresAt = DateTimeOffset.UtcNow.AddHours(hours);

        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO admin_sessions(id, user_id, token_hash, csrf_token, created_at, expires_at)
            VALUES($id,$user,$tokenHash,$csrf,$created,$expires)
            """,
            null,
            ("$id", sessionId),
            ("$user", userId),
            ("$tokenHash", Hashing.Sha256Hex(token)),
            ("$csrf", csrf),
            ("$created", Clock.Now),
            ("$expires", Clock.ToIso(expiresAt)));

        httpContext.Response.Cookies.Append(CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = false,
            Path = "/",
            Expires = expiresAt
        });

        await WriteAuditAsync(connection, "admin", actualUsername, "login", "admin_session", sessionId, null,
            httpContext.Connection.RemoteIpAddress?.ToString());

        return new AdminLoginResponse(token, csrf, actualUsername, expiresAt);
    }

    public async Task<AdminIdentity?> AuthenticateAsync(HttpContext context)
    {
        string? token = null;
        if (context.Request.Cookies.TryGetValue(CookieName, out var cookieToken)) token = cookieToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                token = header["Bearer ".Length..].Trim();
        }

        if (string.IsNullOrWhiteSpace(token)) return null;

        await using var connection = await _db.OpenAsync(context.RequestAborted);
        await using var command = DbUtil.Command(connection,
            """
            SELECT s.id, s.user_id, u.username, s.csrf_token, s.expires_at
            FROM admin_sessions s
            JOIN admin_users u ON u.id = s.user_id
            WHERE s.token_hash=$hash
            """,
            null, ("$hash", Hashing.Sha256Hex(token)));
        await using var reader = await command.ExecuteReaderAsync(context.RequestAborted);
        if (!await reader.ReadAsync(context.RequestAborted)) return null;

        var expiresAtText = reader.GetString(4);
        if (!DateTimeOffset.TryParse(expiresAtText, out var expiresAt) || expiresAt <= DateTimeOffset.UtcNow)
            return null;

        return new AdminIdentity(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), expiresAt);
    }

    public async Task<AdminIdentity> RequireAsync(HttpContext context, bool requireCsrf)
    {
        var identity = await AuthenticateAsync(context);
        if (identity is null)
            throw new ApiException(StatusCodes.Status401Unauthorized, "unauthorized", "管理员未登录或会话已过期。");

        if (requireCsrf)
        {
            var csrf = context.Request.Headers["X-CSRF-Token"].ToString();
            if (string.IsNullOrWhiteSpace(csrf) || !Hashing.FixedTimeEquals(csrf, identity.CsrfToken))
                throw new ApiException(StatusCodes.Status403Forbidden, "invalid_csrf", "缺少或无效的 X-CSRF-Token。");
        }

        return identity;
    }

    public async Task LogoutAsync(HttpContext context)
    {
        string? token = null;
        if (context.Request.Cookies.TryGetValue(CookieName, out var cookieToken)) token = cookieToken;
        if (string.IsNullOrWhiteSpace(token))
        {
            var header = context.Request.Headers.Authorization.ToString();
            if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) token = header["Bearer ".Length..].Trim();
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            await using var connection = await _db.OpenAsync(context.RequestAborted);
            await DbUtil.ExecuteAsync(connection, "DELETE FROM admin_sessions WHERE token_hash=$hash", null,
                ("$hash", Hashing.Sha256Hex(token)));
        }

        context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/", HttpOnly = true, SameSite = SameSiteMode.Lax });
    }

    private static async Task WriteAuditAsync(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        string actorType,
        string actorId,
        string action,
        string? subjectType,
        string? subjectId,
        string? details,
        string? ip)
    {
        await DbUtil.ExecuteAsync(connection,
            """
            INSERT INTO audit_logs(actor_type, actor_id, action, subject_type, subject_id, details_json, ip, created_at)
            VALUES($actorType,$actorId,$action,$subjectType,$subjectId,$details,$ip,$now)
            """,
            null,
            ("$actorType", actorType), ("$actorId", actorId), ("$action", action),
            ("$subjectType", subjectType), ("$subjectId", subjectId), ("$details", details),
            ("$ip", ip), ("$now", Clock.Now));
    }
}

public sealed record BotIdentity(string ServerId, string TokenId, string Name);

public sealed class BotAuthService
{
    private readonly Db _db;

    public BotAuthService(Db db)
    {
        _db = db;
    }

    public async Task<BotIdentity> RequireAsync(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw new ApiException(StatusCodes.Status401Unauthorized, "unauthorized", "缺少 Bot Bearer Token。");

        var token = header["Bearer ".Length..].Trim();
        if (string.IsNullOrWhiteSpace(token))
            throw new ApiException(StatusCodes.Status401Unauthorized, "unauthorized", "Bot Token 不能为空。");

        await using var connection = await _db.OpenAsync(context.RequestAborted);
        await using var command = DbUtil.Command(connection,
            """
            SELECT id, server_id, name FROM bot_tokens
            WHERE token_hash=$hash AND active=1 LIMIT 1
            """,
            null, ("$hash", Hashing.Sha256Hex(token)));
        await using var reader = await command.ExecuteReaderAsync(context.RequestAborted);
        if (!await reader.ReadAsync(context.RequestAborted))
            throw new ApiException(StatusCodes.Status401Unauthorized, "unauthorized", "Bot Token 无效。");

        return new BotIdentity(reader.GetString(1), reader.GetString(0), reader.GetString(2));
    }
}
