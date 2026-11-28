using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Logistics.Api.Services;

public sealed class GameSignatureMiddleware
{
    private readonly RequestDelegate _next;
    private readonly Db _db;
    private readonly ServerKeyStore _keyStore;

    public GameSignatureMiddleware(RequestDelegate next, Db db, ServerKeyStore keyStore)
    {
        _next = next;
        _db = db;
        _keyStore = keyStore;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var serverId = context.Request.Headers["X-Server-Id"].ToString().Trim();
        var timestampText = context.Request.Headers["X-Timestamp"].ToString().Trim();
        var nonce = context.Request.Headers["X-Nonce"].ToString().Trim();
        var signature = context.Request.Headers["X-Signature"].ToString().Trim();

        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(timestampText) ||
            string.IsNullOrWhiteSpace(nonce) || string.IsNullOrWhiteSpace(signature))
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_signature", "缺少游戏服签名请求头。");
            return;
        }

        if (!long.TryParse(timestampText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSeconds))
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_timestamp", "X-Timestamp 必须是 Unix 秒。");
            return;
        }

        var nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (Math.Abs(nowSeconds - unixSeconds) > 300)
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "timestamp_expired", "请求时间戳超出允许范围。");
            return;
        }

        if (nonce.Length is < 8 or > 200)
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_nonce", "X-Nonce 长度不合法。");
            return;
        }

        byte[] bodyBytes;
        await using (var memory = new MemoryStream())
        {
            await context.Request.Body.CopyToAsync(memory, context.RequestAborted);
            bodyBytes = memory.ToArray();
        }

        await using var connection = await _db.OpenAsync(context.RequestAborted);
        var keys = await LoadActiveKeyHashesAsync(connection, serverId, context.RequestAborted);
        if (keys.Count == 0)
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "unknown_server", "未知的游戏服务器。");
            return;
        }

        var signedText = $"{timestampText}\n{nonce}\n";
        var prefixBytes = Encoding.UTF8.GetBytes(signedText);
        var message = new byte[prefixBytes.Length + bodyBytes.Length];
        Buffer.BlockCopy(prefixBytes, 0, message, 0, prefixBytes.Length);
        Buffer.BlockCopy(bodyBytes, 0, message, prefixBytes.Length, bodyBytes.Length);

        var valid = false;
        foreach (var candidate in _keyStore.GetKeys(serverId))
        {
            var hash = Hashing.Sha256Hex(candidate);
            if (!keys.Contains(hash)) continue;
            if (Matches(Encoding.UTF8.GetBytes(candidate), message, signature))
            {
                valid = true;
                break;
            }
        }

        // Some clients derive a signing key by hashing the configured key first.
        if (!valid)
        {
            foreach (var hash in keys)
            {
                if (Matches(Encoding.UTF8.GetBytes(hash), message, signature))
                {
                    valid = true;
                    break;
                }
            }
        }

        if (!valid)
        {
            await WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "invalid_signature", "签名校验失败。");
            return;
        }

        try
        {
            await DbUtil.ExecuteAsync(connection,
                "INSERT INTO server_nonces(server_id, nonce, seen_at) VALUES($server,$nonce,$now)",
                null, ("$server", serverId), ("$nonce", nonce), ("$now", Clock.Now));
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            await WriteErrorAsync(context, StatusCodes.Status409Conflict, "nonce_replayed", "Nonce 已被使用。");
            return;
        }

        context.Items["GameServerId"] = serverId;
        context.Request.Body = new MemoryStream(bodyBytes);
        context.Request.ContentLength = bodyBytes.Length;
        await _next(context);
    }

    private static bool Matches(byte[] key, byte[] message, string signature)
    {
        try
        {
            using var hmac = new HMACSHA256(key);
            var expected = Convert.ToHexString(hmac.ComputeHash(message)).ToLowerInvariant();
            return Hashing.FixedTimeEquals(expected, signature.ToLowerInvariant());
        }
        catch
        {
            return false;
        }
    }

    private static async Task<HashSet<string>> LoadActiveKeyHashesAsync(
        SqliteConnection connection,
        string serverId,
        CancellationToken cancellationToken)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = DbUtil.Command(connection,
            "SELECT key_hash FROM server_keys WHERE server_id=$server AND active=1",
            null, ("$server", serverId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(reader.GetString(0));
        return result;
    }

    private static async Task WriteErrorAsync(HttpContext context, int statusCode, string code, string message)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(AppJson.Serialize(new { code, message }));
    }
}
