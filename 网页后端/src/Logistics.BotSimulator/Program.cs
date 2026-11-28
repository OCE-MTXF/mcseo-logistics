using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

Console.OutputEncoding = Encoding.UTF8;

var baseUrl = Environment.GetEnvironmentVariable("BOT_BASE_URL") ?? "http://127.0.0.1:8787";
var token = Environment.GetEnvironmentVariable("BOT_TOKEN") ?? "demo-bot-token-2026";
var delay = 1800;
var once = false;
var moveRatio = 0.62;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--base-url" when i + 1 < args.Length: baseUrl = args[++i]; break;
        case "--token" when i + 1 < args.Length: token = args[++i]; break;
        case "--delay-ms" when i + 1 < args.Length: delay = int.Parse(args[++i]); break;
        case "--move-ratio" when i + 1 < args.Length: moveRatio = double.Parse(args[++i]); break;
        case "--once": once = true; break;
    }
}

using var http = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.Authorization = new("Bearer", token);

Console.WriteLine($"BotSimulator -> {baseUrl} (token ending {token[^Math.Min(4, token.Length)..]})");
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

while (!cts.IsCancellationRequested)
{
    try
    {
        var task = await GetNextTask();
        if (task is null)
        {
            if (once) break;
            await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
            continue;
        }

        var type = Str(task, "type") ?? "transport";
        var taskId = Str(task, "taskId") ?? Str(task, "id") ?? "";
        var appId = Str(task, "applicationId") ?? "";
        var itemId = Str(task, "itemId") ?? "stone";
        var qty = Int(task, "quantity") ?? 1;
        Console.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] 领取 {type} task={taskId} app={appId} item={itemId} qty={qty}");

        switch (type)
        {
            case "transport":
                await Post($"/api/bot/tasks/{taskId}/status", new { status = "in_transit" });
                await Task.Delay(delay, cts.Token);
                await Post($"/api/bot/tasks/{taskId}/status", new { status = "completed" });
                Console.WriteLine($"  -> 运输完成 {taskId}");
                break;

            case "retarget":
            {
                var changeId = Str(task, "changeId") ?? Str(task, "changeID") ?? "";
                await Post("/api/bot/target-ack", new { changeId, accepted = true, reason = (string?)null });
                Console.WriteLine($"  -> 目标更新已确认 change={changeId}");
                break;
            }

            case "stop":
            {
                var source = task["source"] as JsonObject;
                var serverId = Str(source, "serverId") ?? Str(task, "serverId") ?? "demo-server";
                var dimension = Str(source, "dimension") ?? "minecraft:overworld";
                var x = Int(source, "x") ?? 100;
                var y = Int(source, "y") ?? 64;
                var z = Int(source, "z") ?? 100;
                var moved = Math.Max(1, (int)Math.Floor(qty * moveRatio));
                var body = new
                {
                    movedItems = new[]
                    {
                        new
                        {
                            itemId,
                            quantity = moved,
                            actualLocation = new
                            {
                                serverId,
                                dimension,
                                x = x + 4,
                                y = y + 1,
                                z = z + 2,
                                containerType = "temp_chest",
                                label = "Bot 临时存放点"
                            }
                        }
                    },
                    note = "BotSimulator 停止并上报实际搬出物品"
                };
                await Post($"/api/bot/stop-report?applicationId={Uri.EscapeDataString(appId)}", body);
                Console.WriteLine($"  -> 已停止，上报搬出 {moved}/{qty}");
                break;
            }

            case "recovery":
            {
                var movedQty = Int(task, "movedQty") ?? Int(task, "quantity") ?? qty;
                var recovered = Math.Max(0, (int)Math.Floor(movedQty * 0.8));
                await Post($"/api/bot/recovery/{taskId}/complete", new { recoveredQuantity = recovered, note = "BotSimulator 回收完成（演示差额）" });
                Console.WriteLine($"  -> 回收 {recovered}/{movedQty}");
                break;
            }

            default:
                Console.WriteLine($"  -> 未识别类型 {type}，跳过");
                break;
        }
    }
    catch (OperationCanceledException)
    {
        break;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"BotSimulator error: {ex.Message}");
        if (once) break;
        await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
    }
}

async Task<JsonObject?> GetNextTask()
{
    using var response = await http.GetAsync("/api/bot/tasks/next", cts.Token);
    if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound) return null;
    if (!response.IsSuccessStatusCode)
    {
        var text = await response.Content.ReadAsStringAsync(cts.Token);
        throw new InvalidOperationException($"{(int)response.StatusCode} {text}");
    }
    var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(cts.Token));
    if (node is null) return null;
    if (node is JsonObject obj && obj["data"] is JsonObject data) return data;
    return node as JsonObject;
}

async Task Post(string path, object body)
{
    using var response = await http.PostAsJsonAsync(path, body, cts.Token);
    var text = await response.Content.ReadAsStringAsync(cts.Token);
    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"POST {path} -> {(int)response.StatusCode} {text}");
    if (!string.IsNullOrWhiteSpace(text)) Console.WriteLine($"     {Trim(text)}");
}

static string? Str(JsonNode? node, string key)
{
    if (node is JsonObject o && o.TryGetPropertyValue(key, out var v) && v is not null)
    {
        try { return v.GetValue<string>(); } catch { return v.ToString(); }
    }
    return null;
}

static int? Int(JsonNode? node, string key)
{
    if (node is JsonObject o && o.TryGetPropertyValue(key, out var v) && v is not null)
    {
        try { return v.GetValue<int>(); } catch { }
    }
    return null;
}

static string Trim(string text) => text.Length <= 500 ? text : text[..500] + "…";
