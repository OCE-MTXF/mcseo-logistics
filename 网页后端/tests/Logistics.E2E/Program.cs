using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

var root = FindRoot();
var temp = Path.Combine(root, "网页后端", "data", "e2e-runtime", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
Directory.CreateDirectory(temp);
var appDb = Path.Combine(temp, "app.db");
var queueDb = Path.Combine(temp, "queue.db");
var appPort = Random.Shared.Next(18080, 18980);
var queuePort = appPort + 1;
var baseUrl = $"http://127.0.0.1:{appPort}";
var queueUrl = $"http://127.0.0.1:{queuePort}";
var apiDll = Path.Combine(root, "网页后端", "src", "Logistics.Api", "bin", "Release", "net10.0", "Logistics.Api.dll");
var queueDll = Path.Combine(root, "网页后端", "src", "Logistics.QueueBroker", "bin", "Release", "net10.0", "Logistics.QueueBroker.dll");
var schema = Path.Combine(root, "网页后端", "db", "schema.sql");
var queueSchema = Path.Combine(root, "网页后端", "db", "queue-schema.sql");
if (!File.Exists(apiDll) || !File.Exists(queueDll))
    throw new FileNotFoundException("请先执行 dotnet build LogisticsSystem.slnx -c Release");

Console.WriteLine($"E2E 临时目录: {temp}");
Console.WriteLine($"API: {baseUrl}  Queue: {queueUrl}");
var queueProcess = StartDotnet(queueDll, new Dictionary<string, string?>
{
    ["QUEUE_PORT"] = queuePort.ToString(),
    ["QUEUE_DB_PATH"] = queueDb,
    ["QUEUE_SCHEMA_PATH"] = queueSchema,
    ["QUEUE_INTERNAL_TOKEN"] = "e2e-queue-token"
}, Path.Combine(temp, "queue.log"));
Process? apiProcess = null;
try
{
    await WaitHealthy($"{queueUrl}/health");
    apiProcess = StartDotnet(apiDll, new Dictionary<string, string?>
    {
        ["APP_PORT"] = appPort.ToString(),
        ["APP_SCHEMA_PATH"] = schema,
        ["APP_DB_PATH"] = appDb,
        ["QUEUE_URL"] = queueUrl,
        ["QUEUE_INTERNAL_TOKEN"] = "e2e-queue-token",
        ["ADMIN_USERNAME"] = "admin",
        ["ADMIN_PASSWORD"] = "Admin@123456",
        ["GAME_SERVER_KEY"] = "e2e-game-key",
        ["BOT_TOKEN"] = "e2e-bot-token",
        ["ASPNETCORE_ENVIRONMENT"] = "Production"
    }, Path.Combine(temp, "api.log"));
    await WaitHealthy($"{baseUrl}/api/health");

    SeedInventory(appDb);
    using var http = CreateHttp();
    var login = await Login(http);
    var csrf = login.CsrfToken;

    await Scenario1_NormalDelivery(http, csrf);
    await Scenario2_TargetChange(http, csrf);
    await Scenario3_TerminateAndRecover(http, csrf);
    await Scenario4_BotFailure(http, csrf);
    await Scenario5_FabricContainerScan(http, csrf);
    await Scenario6_OpenApiBarrelQuery(http);
    await Scenario7_ScanFeedsInventory(http, csrf);

    Console.WriteLine("\n================ E2E 全部通过 ================");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("\nE2E FAILED: " + ex);
    Console.Error.WriteLine("API log tail:");
    var apiLog = Path.Combine(temp, "api.log");
    if (File.Exists(apiLog)) Console.Error.WriteLine(string.Join('\n', File.ReadLines(apiLog).TakeLast(40)));
    return 1;
}
finally
{
    TryKill(apiProcess);
    TryKill(queueProcess);
}

async Task Scenario1_NormalDelivery(HttpClient http, string csrf)
{
    Console.WriteLine("\n--- 场景1：申请 → 审批 → 下发冻结 → Bot 完成 ---");
    var app = await CreateApplication(http, "Steve", "普通运送：20 个石头到基地仓库", "stone", 20, 100, 64, 100, "chest", 200, 70, 200, "chest");
    Assert(app.Status == ApplicationStatus.PendingApproval, "1.1 申请进入待审批");
    var approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/approve", new { }, csrf);
    if (approved.Status == ApplicationStatus.Approved)
        approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/dispatch", new { }, csrf);
    Assert(approved.Status == ApplicationStatus.Dispatched, "1.2 审批后自动下发");
    var stock = await GetStoneStock(http);
    Assert(stock.Available == 480 && stock.Frozen == 20, $"1.3 预扣 20：available={stock.Available}, frozen={stock.Frozen}");

    var task = await BotNext(http);
    Assert(task is not null && task.Type == "transport", "1.4 Bot 领取搬运任务");
    await BotStatus(http, task!.TaskId, "in_transit");
    await BotStatus(http, task.TaskId, "completed");
    var final = await GetApplication(http, app.Id, "Steve");
    Assert(final.Status == ApplicationStatus.Completed, "1.5 状态完成");
    stock = await GetStoneStock(http);
    Assert(stock.Available == 480 && stock.Frozen == 0, $"1.6 核销完成：available={stock.Available}, frozen={stock.Frozen}");
    Console.WriteLine("场景1 通过");
}

async Task Scenario2_TargetChange(HttpClient http, string csrf)
{
    Console.WriteLine("\n--- 场景2：执行中改目标+数量 → 审批 → Bot 确认 ---");
    var app = await CreateApplication(http, "Alex", "变更测试：40 个石头送往临时营地，随后改到新营地并增加到 50", "stone", 40, 100, 64, 100, "chest", 300, 70, 300, "chest");
    var approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/approve", new { }, csrf);
    if (approved.Status == ApplicationStatus.Approved)
        approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/dispatch", new { }, csrf);
    Assert(approved.Status == ApplicationStatus.Dispatched, "2.1 已下发");
    var task = await BotNext(http);
    Assert(task is not null && task.Type == "transport", "2.2 Bot 领取");
    await BotStatus(http, task!.TaskId, "in_transit");

    var target = new LocationDto("demo-server", "minecraft:overworld", 310, 70, 310, "barrel", "新营地");
    var changed = await PostJson<ApplicationDto>(http, $"/api/applications/{app.Id}/change", new { gameId = "Alex", newTarget = target, newQuantity = 50, targetBlock = "barrel" }, csrf: null);
    Assert(changed.Status == ApplicationStatus.ChangePending, "2.3 进入变更待审批");
    var changeId = changed.ActiveChange!.Id;
    await AdminPost<object>(http, $"/api/admin/changes/{changeId}/approve", new { }, csrf);
    var retarget = await BotNext(http);
    Assert(retarget is not null && retarget.Type == "retarget", "2.4 Bot 收到改目标");
    var ack = await BotTargetAck(http, changeId, true);
    Assert(ack.Target.X == 310 && ack.Quantity == 50, $"2.5 Bot 确认新目标 qty={ack.Quantity}");
    var stock = await GetStoneStock(http);
    Assert(stock.Available == 430 && stock.Frozen == 50, $"2.6 数量差额预扣：available={stock.Available}, frozen={stock.Frozen}");
    await BotStatus(http, task.TaskId, "completed");
    var final = await GetApplication(http, app.Id, "Alex");
    Assert(final.Status == ApplicationStatus.Completed && final.Quantity == 50, "2.7 按新数量完成");
    stock = await GetStoneStock(http);
    Assert(stock.Available == 430 && stock.Frozen == 0, $"2.8 核销完成：available={stock.Available}, frozen={stock.Frozen}");
    Console.WriteLine("场景2 通过");
}

async Task Scenario3_TerminateAndRecover(HttpClient http, string csrf)
{
    Console.WriteLine("\n--- 场景3：执行中终止 → 上报搬出 → 回收 → 差额挂账 ---");
    var app = await CreateApplication(http, "TermTester", "执行中终止并回收：30 个石头，已搬出 18 个", "stone", 30, 100, 64, 100, "chest", 400, 70, 400, "chest");
    var approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/approve", new { }, csrf);
    if (approved.Status == ApplicationStatus.Approved)
        approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/dispatch", new { }, csrf);
    var task = await BotNext(http);
    Assert(task is not null && task.Type == "transport", "3.1 已领取");
    await BotStatus(http, task!.TaskId, "in_transit");
    var term = await PostJson<ApplicationDto>(http, $"/api/applications/{app.Id}/terminate", new { gameId = "TermTester", reason = "玩家取消远征地，需要回收" }, null);
    Assert(term.ActiveTermination is not null, "3.2 终止申请已创建");
    var termId = term.ActiveTermination!.Id;
    var terminated = await AdminPost<ApplicationDto>(http, $"/api/admin/terminations/{termId}/approve", new { }, csrf);
    Assert(terminated.Status == ApplicationStatus.Terminating, "3.3 状态终止中");
    var stop = await BotNext(http);
    Assert(stop is not null && stop.Type == "stop", "3.4 Bot 收到停止指令");
    var moved = new[]
    {
        new { itemId = "stone", quantity = 18, actualLocation = new LocationDto("demo-server", "minecraft:overworld", 104, 65, 102, "chest", "Bot临时存放点") }
    };
    await PostJson<object>(http, $"/api/bot/stop-report?applicationId={app.Id}", new { movedItems = moved, note = "实际搬出18" }, null, botToken: true);
    var recycling = await GetApplication(http, app.Id, "TermTester");
    Assert(recycling.Status == ApplicationStatus.Recycling, "3.5 转入回收中");
    var stock = await GetStoneStock(http);
    Assert(stock.Available == 412 && stock.Frozen == 18, $"3.6 未搬出12释放：available={stock.Available}, frozen={stock.Frozen}");
    var recovery = await BotNext(http);
    Assert(recovery is not null && recovery.Type == "recovery", "3.7 Bot 领取回收任务");
    await PostJson<object>(http, $"/api/bot/recovery/{recovery!.TaskId}/complete", new { recoveredQuantity = 14, note = "回收14，差4" }, null, botToken: true);
    var final = await GetApplication(http, app.Id, "TermTester");
    Assert(final.Status == ApplicationStatus.Terminated, "3.8 申请已终止");
    stock = await GetStoneStock(http);
    Assert(stock.Available == 426 && stock.Frozen == 0 && stock.Discrepancy == 4, $"3.9 回滚并挂账4：available={stock.Available}, frozen={stock.Frozen}, discrepancy={stock.Discrepancy}");
    Console.WriteLine("场景3 通过");
}

async Task Scenario4_BotFailure(HttpClient http, string csrf)
{
    Console.WriteLine("\n--- 场景4：Bot 执行失败 → 冻结回滚 ---");
    var app = await CreateApplication(http, "FailTester", "失败回滚测试：10 个石头", "stone", 10, 100, 64, 100, "chest", 500, 70, 500, "chest");
    var approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/approve", new { }, csrf);
    if (approved.Status == ApplicationStatus.Approved)
        approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/dispatch", new { }, csrf);
    var task = await BotNext(http);
    Assert(task is not null && task.Type == "transport", "4.1 Bot 领取");
    await BotStatus(http, task!.TaskId, "failed", "模拟机器人卡住");
    var final = await GetApplication(http, app.Id, "FailTester");
    Assert(final.Status == ApplicationStatus.ExecutionFailed, "4.2 状态执行失败");
    var stock = await GetStoneStock(http);
    Assert(stock.Available == 426 && stock.Frozen == 0, $"4.3 冻结已回滚：available={stock.Available}, frozen={stock.Frozen}");
    Console.WriteLine("场景4 通过");
}

async Task Scenario5_FabricContainerScan(HttpClient http, string csrf)
{
    Console.WriteLine("\n--- 场景5：Fabric 区域扫描 → 混装容器告警 ---");
    var pos = new ContainerScanPosition(10, 0, 10);
    var requestBody = new ContainerScanUploadRequest(
        "demo-server",
        "scan-e2e-" + Guid.NewGuid().ToString("N")[..8],
        "channel-1",
        "minecraft:overworld",
        DateTimeOffset.UtcNow.ToString("O"),
        new[]
        {
            new ContainerScanRecord("channel-1", pos, "minecraft:barrel", "minecraft:stone", 64, false),
            new ContainerScanRecord("channel-1", pos, "minecraft:barrel", "minecraft:dirt", 12, true)
        });
    var json = JsonSerializer.Serialize(requestBody, jsonOptions);
    var bodyBytes = Encoding.UTF8.GetBytes(json);
    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
    var nonce = Guid.NewGuid().ToString("N");
    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("e2e-game-key"));
    var signingBytes = Encoding.UTF8.GetBytes(timestamp + "\n" + nonce + "\n").Concat(bodyBytes).ToArray();
    var signature = Convert.ToHexString(hmac.ComputeHash(signingBytes)).ToLowerInvariant();

    using var request = new HttpRequestMessage(HttpMethod.Post, "/api/game/container-scan")
    {
        Content = new ByteArrayContent(bodyBytes)
    };
    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
    request.Headers.Add("X-Server-Id", "demo-server");
    request.Headers.Add("X-Timestamp", timestamp);
    request.Headers.Add("X-Nonce", nonce);
    request.Headers.Add("X-Signature", signature);
    using var response = await http.SendAsync(request);
    var responseText = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"container scan -> {(int)response.StatusCode} {responseText}");
    var scan = JsonSerializer.Deserialize<ContainerScanUploadResponse>(responseText, jsonOptions)!;
    Assert(scan.AcceptedContainers == 1 && scan.AcceptedRecords == 2 && scan.MixedContainers == 1,
        $"5.1 扫描上传聚合结果：containers={scan.AcceptedContainers}, records={scan.AcceptedRecords}, mixed={scan.MixedContainers}");

    var containers = await AdminGet<JsonElement>(http, "/api/admin/channel-containers?channelId=channel-1");
    var mixed = containers.EnumerateArray().FirstOrDefault(x =>
        x.GetProperty("x").GetInt32() == 10 && x.GetProperty("y").GetInt32() == 0 && x.GetProperty("z").GetInt32() == 10);
    Assert(mixed.ValueKind != JsonValueKind.Undefined && mixed.GetProperty("hasDifferentItems").GetBoolean(),
        "5.2 通道容器标记为混装");
    var alerts = await AdminGet<JsonElement>(http, "/api/admin/alerts");
    Assert(alerts.EnumerateArray().Any(x => x.GetProperty("code").GetString() == "container_mixed_items"),
        "5.3 后台生成 container_mixed_items 告警");
    Console.WriteLine("场景5 通过");
}

async Task Scenario7_ScanFeedsInventory(HttpClient http, string csrf)
{
    Console.WriteLine("\n--- 场景7：区域扫描的容器自动进入可下发库存 ---");
    var position = new ContainerScanPosition(40, 0, 40);
    var scan = await PostSignedScan(http, "channel-1", new[]
    {
        new ContainerScanRecord("channel-1", position, "minecraft:barrel", "minecraft:stone", 24, false)
    });
    Assert(scan.AcceptedContainers == 1 && scan.AcceptedRecords == 1, "7.1 扫描上传成功");

    var storage = await AdminGet<JsonElement>(http, "/api/admin/storage");
    var row = storage.EnumerateArray().FirstOrDefault(x =>
        x.GetProperty("x").GetInt32() == 40 && x.GetProperty("y").GetInt32() == 0 &&
        x.GetProperty("z").GetInt32() == 40 && x.GetProperty("itemId").GetString() == "stone");
    Assert(row.ValueKind != JsonValueKind.Undefined, "7.2 扫描到的容器出现在库存表");
    Assert(row.GetProperty("reportedQty").GetInt32() == 24 && row.GetProperty("availableQty").GetInt32() == 24,
        "7.3 上报 24、可用 24（无冻结无差异）");
    Assert(row.GetProperty("containerType").GetString() == "barrel", "7.4 容器类型归一化为 barrel");

    var app = await CreateApplication(http, "ScanSteve", "扫描库存直接下发：10 个石头", "stone", 10,
        40, 0, 40, "minecraft:barrel", 44, 0, 44, "minecraft:barrel");
    var approved = await AdminPost<ApplicationDto>(http, $"/api/admin/applications/{app.Id}/approve", new { }, csrf);
    Assert(approved.Status == ApplicationStatus.Dispatched, "7.5 审批后自动下发（扫描库存即可下单）");

    var frozenRow = (await AdminGet<JsonElement>(http, "/api/admin/storage")).EnumerateArray().First(x =>
        x.GetProperty("x").GetInt32() == 40 && x.GetProperty("y").GetInt32() == 0 &&
        x.GetProperty("z").GetInt32() == 40 && x.GetProperty("itemId").GetString() == "stone");
    Assert(frozenRow.GetProperty("availableQty").GetInt32() == 14 && frozenRow.GetProperty("frozenQty").GetInt32() == 10,
        "7.6 下发后冻结 10、可用 14");

    var task = await BotNext(http);
    Assert(task is not null && task.Type == "transport", "7.7 Bot 领取搬运任务");
    await BotStatus(http, task!.TaskId, "in_transit");
    await BotStatus(http, task.TaskId, "completed");
    var final = await GetApplication(http, app.Id, "ScanSteve");
    Assert(final.Status == ApplicationStatus.Completed, "7.8 申请完成");
    var settled = (await AdminGet<JsonElement>(http, "/api/admin/storage")).EnumerateArray().First(x =>
        x.GetProperty("x").GetInt32() == 40 && x.GetProperty("y").GetInt32() == 0 &&
        x.GetProperty("z").GetInt32() == 40 && x.GetProperty("itemId").GetString() == "stone");
    Assert(settled.GetProperty("frozenQty").GetInt32() == 0, "7.9 冻结核销完毕");
    Console.WriteLine("场景7 通过");
}

async Task<ContainerScanUploadResponse> PostSignedScan(HttpClient http, string channelId, ContainerScanRecord[] records)
{
    var requestBody = new ContainerScanUploadRequest(
        "demo-server",
        "scan-e2e-" + Guid.NewGuid().ToString("N")[..8],
        channelId,
        "minecraft:overworld",
        DateTimeOffset.UtcNow.ToString("O"),
        records);
    var json = JsonSerializer.Serialize(requestBody, jsonOptions);
    var bodyBytes = Encoding.UTF8.GetBytes(json);
    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
    var nonce = Guid.NewGuid().ToString("N");
    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("e2e-game-key"));
    var signingBytes = Encoding.UTF8.GetBytes(timestamp + "\n" + nonce + "\n").Concat(bodyBytes).ToArray();
    var signature = Convert.ToHexString(hmac.ComputeHash(signingBytes)).ToLowerInvariant();

    using var request = new HttpRequestMessage(HttpMethod.Post, "/api/game/container-scan")
    {
        Content = new ByteArrayContent(bodyBytes)
    };
    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
    request.Headers.Add("X-Server-Id", "demo-server");
    request.Headers.Add("X-Timestamp", timestamp);
    request.Headers.Add("X-Nonce", nonce);
    request.Headers.Add("X-Signature", signature);
    using var response = await http.SendAsync(request);
    var responseText = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"container scan -> {(int)response.StatusCode} {responseText}");
    return JsonSerializer.Deserialize<ContainerScanUploadResponse>(responseText, jsonOptions)!;
}
async Task<ApplicationDto> CreateApplication(HttpClient http, string gameId, string requirement, string itemId, int quantity,
    int sx, int sy, int sz, string sc, int tx, int ty, int tz, string tc)
{
    var body = new ApplicationCreateRequest(gameId, requirement, itemId, quantity,
        new LocationDto("demo-server", "minecraft:overworld", sx, sy, sz, sc, "主仓库"),
        new LocationDto("demo-server", "minecraft:overworld", tx, ty, tz, tc, "目标容器"), tc);
    return await PostJson<ApplicationDto>(http, "/api/applications", body, null);
}

async Task Scenario6_OpenApiBarrelQuery(HttpClient http)
{
    Console.WriteLine("\n--- 场景6：开放 API 查询木桶坐标与内部物品 ---");
    var list = await http.GetFromJsonAsync<JsonElement>("/api/open/v1/barrels?channelId=channel-1");
    Assert(list.GetProperty("total").GetInt32() == 1, "6.1 OPEN API 返回木桶总数");
    var barrel = list.GetProperty("barrels")[0];
    Assert(barrel.GetProperty("x").GetInt32() == 10 && barrel.GetProperty("y").GetInt32() == 0 &&
           barrel.GetProperty("z").GetInt32() == 10, "6.2 OPEN API 返回木桶坐标");
    Assert(barrel.GetProperty("items").GetArrayLength() == 2, "6.3 OPEN API 返回桶内物品明细");

    var detail = await http.GetFromJsonAsync<JsonElement>(
        "/api/open/v1/barrels/demo-server/10/0/10?channelId=channel-1&dimension=minecraft%3Aoverworld");
    Assert(detail.GetProperty("items").GetArrayLength() == 2 && detail.GetProperty("hasDifferentItems").GetBoolean(),
        "6.4 OPEN API 单桶详情包含混装标记");
    Console.WriteLine("场景6 通过");
}

async Task<ApplicationDto> GetApplication(HttpClient http, string id, string gameId) =>
    await http.GetFromJsonAsync<ApplicationDto>($"/api/applications/{id}?gameId={gameId}") ?? throw new Exception("application empty");

async Task<LoginResponse> Login(HttpClient http)
{
    var response = await http.PostAsJsonAsync("/api/admin/login", new AdminLoginRequest("admin", "Admin@123456"));
    response.EnsureSuccessStatusCode();
    return await response.Content.ReadFromJsonAsync<LoginResponse>(jsonOptions) ?? throw new Exception("login empty");
}

async Task<T> AdminPost<T>(HttpClient http, string path, object body, string csrf)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
    request.Headers.Add("X-CSRF-Token", csrf);
    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"POST {path} -> {(int)response.StatusCode} {text}");
    if (typeof(T) == typeof(object)) return default!;
    return JsonSerializer.Deserialize<T>(text, jsonOptions) ?? throw new Exception("empty body");
}

async Task<T> PostJson<T>(HttpClient http, string path, object body, string? csrf, bool botToken = false)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
    if (csrf is not null) request.Headers.Add("X-CSRF-Token", csrf);
    if (botToken) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "e2e-bot-token");
    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"POST {path} -> {(int)response.StatusCode} {text}");
    if (typeof(T) == typeof(object)) return default!;
    return JsonSerializer.Deserialize<T>(text, jsonOptions) ?? throw new Exception("empty body");
}

async Task<BotTaskDto?> BotNext(HttpClient http)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, "/api/bot/tasks/next");
    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "e2e-bot-token");
    using var response = await http.SendAsync(request);
    if (response.StatusCode == HttpStatusCode.NoContent) return null;
    var text = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"GET bot task -> {(int)response.StatusCode} {text}");
    return JsonSerializer.Deserialize<BotTaskDto>(text, jsonOptions);
}

async Task<BotTaskDto> BotStatus(HttpClient http, string taskId, string status, string? reason = null)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/bot/tasks/{taskId}/status")
    {
        Content = JsonContent.Create(new { status, reason })
    };
    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "e2e-bot-token");
    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"bot status -> {(int)response.StatusCode} {text}");
    return JsonSerializer.Deserialize<BotTaskDto>(text, jsonOptions)!;
}

async Task<ApplicationDto> BotTargetAck(HttpClient http, string changeId, bool accepted)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, "/api/bot/target-ack")
    {
        Content = JsonContent.Create(new { changeId, accepted })
    };
    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "e2e-bot-token");
    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"target ack -> {(int)response.StatusCode} {text}");
    return JsonSerializer.Deserialize<ApplicationDto>(text, jsonOptions)!;
}

async Task<StockView> GetStoneStock(HttpClient http)
{
    var list = await AdminGet<JsonElement>(http, "/api/admin/storage");
    foreach (var row in list.EnumerateArray())
    {
        if (row.GetProperty("x").GetInt32() == 100 && row.GetProperty("y").GetInt32() == 64 && row.GetProperty("z").GetInt32() == 100 &&
            row.GetProperty("itemId").GetString() is "stone" or "minecraft:stone")
        {
            return new StockView(
                row.GetProperty("availableQty").GetInt32(),
                row.GetProperty("frozenQty").GetInt32(),
                row.GetProperty("discrepancyQty").GetInt32());
        }
    }
    throw new Exception("stone stock not found");
}

async Task<T> AdminGet<T>(HttpClient http, string path)
{
    using var response = await http.GetAsync(path);
    var text = await response.Content.ReadAsStringAsync();
    if (!response.IsSuccessStatusCode) throw new Exception($"GET {path} -> {(int)response.StatusCode} {text}");
    return JsonSerializer.Deserialize<T>(text, jsonOptions) ?? throw new Exception("empty body");
}

void SeedInventory(string dbPath)
{
    using var conn = new SqliteConnection($"Data Source={dbPath}");
    conn.Open();
    using var tx = conn.BeginTransaction();
    var now = DateTime.UtcNow.ToString("O");
    var rows = new (string Item, int Qty, int Slot)[]
    {
        ("stone", 500, 0), ("oak_log", 200, 1), ("diamond", 32, 2), ("iron_ingot", 100, 3), ("bread", 64, 4)
    };
    foreach (var row in rows)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO storage_slots(server_id,dimension,x,y,z,container_type,slot,item_id,quantity,scan_id,updated_at)
            VALUES('demo-server','minecraft:overworld',100,64,100,'chest',$slot,$item,$qty,'e2e-seed',$now);
            INSERT OR REPLACE INTO inventory_stock(server_id,dimension,x,y,z,container_type,item_id,reported_qty,available_qty,frozen_qty,discrepancy_qty,version,updated_at)
            VALUES('demo-server','minecraft:overworld',100,64,100,'chest',$item,$qty,$qty,0,0,1,$now);
            """;
        cmd.Parameters.AddWithValue("$slot", row.Slot);
        cmd.Parameters.AddWithValue("$item", row.Item);
        cmd.Parameters.AddWithValue("$qty", row.Qty);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
    }
    tx.Commit();
}

async Task WaitHealthy(string url)
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
    for (var i = 0; i < 60; i++)
    {
        try
        {
            using var response = await client.GetAsync(url);
            if (response.IsSuccessStatusCode) return;
        }
        catch { }
        await Task.Delay(500);
    }
    throw new Exception("service health timeout: " + url);
}

HttpClient CreateHttp()
{
    var handler = new HttpClientHandler { UseCookies = true, CookieContainer = new CookieContainer(), AllowAutoRedirect = true };
    return new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
}

static Process StartDotnet(string dll, Dictionary<string, string?> env, string logPath)
{
    var psi = new ProcessStartInfo("dotnet", $"\"{dll}\"")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
        WorkingDirectory = Path.GetDirectoryName(dll)!
    };
    foreach (var (k, v) in env) psi.Environment[k] = v;
    var p = Process.Start(psi)!;
    var writer = new StreamWriter(logPath, append: true) { AutoFlush = true };
    p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (writer) writer.WriteLine(e.Data); };
    p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (writer) writer.WriteLine(e.Data); };
    p.BeginOutputReadLine();
    p.BeginErrorReadLine();
    return p;
}

static void TryKill(Process? p)
{
    if (p is null || p.HasExited) return;
    try { p.Kill(entireProcessTree: true); p.WaitForExit(3000); } catch { }
}

static void Assert(bool condition, string message)
{
    Console.WriteLine((condition ? "  ✓ " : "  ✗ ") + message);
    if (!condition) throw new Exception("断言失败: " + message);
}

static string FindRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "LogisticsSystem.slnx"))) return dir.FullName;
        dir = dir.Parent;
    }
    throw new DirectoryNotFoundException("solution root not found");
}

record LoginResponse(string Token, string CsrfToken, string Username, DateTimeOffset ExpiresAt);
record StockView(int Available, int Frozen, int Discrepancy);
