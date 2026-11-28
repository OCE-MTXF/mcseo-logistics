using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Logistics.Api.Infrastructure;

public static class AppJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public static string Serialize(object? value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        return JsonSerializer.Deserialize<T>(json, Options);
    }
}

public static class Clock
{
    public static string Now => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string ToIso(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}

public static class Ids
{
    public static string New(string prefix) =>
        prefix + "-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    public static string Short(string prefix) =>
        prefix + "-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
}

public static class Normalization
{
    public static string ItemId(string? value) => StripMinecraftPrefix(value);

    public static string ContainerType(string? value) => StripMinecraftPrefix(value);

    public static Logistics.Contracts.LocationDto Location(Logistics.Contracts.LocationDto location) => new(
        location.ServerId,
        location.Dimension,
        location.X,
        location.Y,
        location.Z,
        ContainerType(location.ContainerType),
        location.Label);

    private static string StripMinecraftPrefix(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.StartsWith("minecraft:", StringComparison.OrdinalIgnoreCase)
            ? trimmed["minecraft:".Length..]
            : trimmed;
    }
}

public static class Hashing
{
    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static string RandomToken(int bytes = 32) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
            .Replace("+", "-", StringComparison.Ordinal)
            .Replace("/", "_", StringComparison.Ordinal)
            .TrimEnd('=');

    public static bool FixedTimeEquals(string left, string right)
    {
        var a = Encoding.UTF8.GetBytes(left);
        var b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public static string HmacHex(string key, string data)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
    }
}

public sealed class ApiException : Exception
{
    public int StatusCode { get; }
    public string Code { get; }

    public ApiException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }
}

public static class ApiResults
{
    public static IResult Error(int statusCode, string code, string message) =>
        Results.Json(new ErrorBody(code, message), statusCode: statusCode);

    public static IResult Ok() => Results.Json(new { ok = true });

    private sealed record ErrorBody(string Code, string Message);
}

public sealed class ErrorHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ErrorHandlingMiddleware> _logger;

    public ErrorHandlingMiddleware(RequestDelegate next, ILogger<ErrorHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (ApiException ex)
        {
            await WriteAsync(context, ex.StatusCode, ex.Code, ex.Message);
        }
        catch (BadHttpRequestException ex)
        {
            await WriteAsync(context, StatusCodes.Status400BadRequest, "invalid_request", ex.Message);
        }
        catch (JsonException)
        {
            await WriteAsync(context, StatusCodes.Status400BadRequest, "invalid_json", "请求 JSON 格式不正确。");
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            await WriteAsync(context, StatusCodes.Status409Conflict, "conflict", "数据冲突，请重试。");
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception while processing {Path}", context.Request.Path);
            await WriteAsync(context, StatusCodes.Status500InternalServerError, "internal_error", "服务器内部错误。");
        }
    }

    private static async Task WriteAsync(HttpContext context, int statusCode, string code, string message)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(AppJson.Serialize(new { code, message }));
    }
}

public static class BodyReader
{
    public static async Task<T?> ReadAsync<T>(HttpContext context)
    {
        context.Request.EnableBuffering();
        context.Request.Body.Position = 0;
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var text = await reader.ReadToEndAsync();
        context.Request.Body.Position = 0;
        if (string.IsNullOrWhiteSpace(text)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(text, AppJson.Options);
        }
        catch (JsonException)
        {
            throw new ApiException(StatusCodes.Status400BadRequest, "invalid_json", "请求 JSON 格式不正确。");
        }
    }
}

public static class Validation
{
    public static string Required(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ApiException(StatusCodes.Status400BadRequest, "validation_error", $"字段 {field} 不能为空。");
        return value.Trim();
    }

    public static int Positive(int value, string field)
    {
        if (value <= 0)
            throw new ApiException(StatusCodes.Status400BadRequest, "validation_error", $"字段 {field} 必须大于 0。");
        return value;
    }

    public static void Location(Logistics.Contracts.LocationDto? location, string field)
    {
        if (location is null)
            throw new ApiException(StatusCodes.Status400BadRequest, "validation_error", $"字段 {field} 不能为空。");
        Required(location.ServerId, field + ".serverId");
        Required(location.Dimension, field + ".dimension");
        Required(location.ContainerType, field + ".containerType");
    }
}
