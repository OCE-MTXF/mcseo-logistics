using System.Net;
using System.Net.Http.Json;
using Logistics.Api.Infrastructure;
using Logistics.Contracts;

namespace Logistics.Api.Services;

public sealed class QueueException : Exception
{
    public int StatusCode { get; }

    public QueueException(int statusCode, string message) : base(message)
    {
        StatusCode = statusCode;
    }
}

public sealed class QueueClient
{
    private readonly HttpClient _http;

    public QueueClient(string baseUrl, string internalToken)
    {
        var normalized = string.IsNullOrWhiteSpace(baseUrl) ? "http://127.0.0.1:8788" : baseUrl.TrimEnd('/');
        _http = new HttpClient
        {
            BaseAddress = new Uri(normalized + "/"),
            Timeout = TimeSpan.FromSeconds(10)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("X-Internal-Token", internalToken);
    }

    public async Task<QueuePublishResponse> PublishAsync(QueuePublishRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("internal/publish", request, AppJson.Options, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new QueueException((int)response.StatusCode, $"Queue publish 失败: {(int)response.StatusCode} {text}");
            }
            return await response.Content.ReadFromJsonAsync<QueuePublishResponse>(AppJson.Options, cancellationToken)
                   ?? throw new QueueException(500, "Queue publish 返回空响应");
        }
        catch (QueueException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new QueueException(503, "QueueBroker 不可用: " + ex.Message);
        }
    }

    public async Task<QueueClaimResponse?> ClaimAsync(string consumer, string? serverId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("internal/claim", new QueueClaimRequest(consumer, serverId), AppJson.Options, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NoContent) return null;
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new QueueException((int)response.StatusCode, $"Queue claim 失败: {text}");
            }
            return await response.Content.ReadFromJsonAsync<QueueClaimResponse>(AppJson.Options, cancellationToken);
        }
        catch (QueueException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new QueueException(503, "QueueBroker 不可用: " + ex.Message);
        }
    }

    public async Task AckAsync(QueueAckRequest request, CancellationToken cancellationToken = default)
    {
        await PostNoContentAsync("internal/ack", request, cancellationToken);
    }

    public async Task NackAsync(QueueNackRequest request, CancellationToken cancellationToken = default)
    {
        await PostNoContentAsync("internal/nack", request, cancellationToken);
    }

    public async Task<QueueStatsDto?> StatsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http.GetAsync("internal/stats", cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadFromJsonAsync<QueueStatsDto>(AppJson.Options, cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<QueueMessageDto>> MessagesAsync(string? status, int limit = 100, CancellationToken cancellationToken = default)
    {
        try
        {
            var query = $"internal/messages?limit={Math.Clamp(limit, 1, 500)}";
            if (!string.IsNullOrWhiteSpace(status)) query += "&status=" + Uri.EscapeDataString(status);
            using var response = await _http.GetAsync(query, cancellationToken);
            if (!response.IsSuccessStatusCode) return new List<QueueMessageDto>();
            return await response.Content.ReadFromJsonAsync<List<QueueMessageDto>>(AppJson.Options, cancellationToken)
                   ?? new List<QueueMessageDto>();
        }
        catch
        {
            return new List<QueueMessageDto>();
        }
    }

    public async Task<QueueMessageDto?> RequeueAsync(string messageId, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http.PostAsync($"internal/requeue/{Uri.EscapeDataString(messageId)}", null, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new QueueException((int)response.StatusCode, $"Queue requeue 失败: {text}");
            }
            return await response.Content.ReadFromJsonAsync<QueueMessageDto>(AppJson.Options, cancellationToken);
        }
        catch (QueueException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new QueueException(503, "QueueBroker 不可用: " + ex.Message);
        }
    }

    private async Task PostNoContentAsync<T>(string path, T body, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync(path, body, AppJson.Options, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new QueueException((int)response.StatusCode, $"Queue 请求失败: {text}");
            }
        }
        catch (QueueException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new QueueException(503, "QueueBroker 不可用: " + ex.Message);
        }
    }
}
