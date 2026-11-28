using Logistics.Api.Data;
using Logistics.Api.Endpoints;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);

var portText = Environment.GetEnvironmentVariable("APP_PORT");
if (!int.TryParse(portText, out var port) || port <= 0) port = 8787;
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});

var contentRoot = builder.Environment.ContentRootPath;
var schemaPath = AppPaths.ResolveSchemaPath(contentRoot);
var databasePath = AppPaths.ResolveDbPath(contentRoot, schemaPath);
var itemsSamplePath = AppPaths.ResolveItemsSamplePath(schemaPath);

builder.Services.AddSingleton(new Db(databasePath));
builder.Services.AddSingleton<ServerKeyStore>();
var queueUrl = Environment.GetEnvironmentVariable("QUEUE_URL");
if (string.IsNullOrWhiteSpace(queueUrl)) queueUrl = "http://127.0.0.1:8788";
var queueToken = Environment.GetEnvironmentVariable("QUEUE_INTERNAL_TOKEN");
if (string.IsNullOrWhiteSpace(queueToken)) queueToken = "dev-queue-token";
builder.Services.AddSingleton(new QueueClient(queueUrl, queueToken));
builder.Services.AddSingleton<InventoryService>();
builder.Services.AddScoped<AdminAuthService>();
builder.Services.AddScoped<BotAuthService>();
builder.Services.AddScoped<ApplicationService>();
builder.Services.AddScoped<DispatchService>();
builder.Services.AddScoped<BotTaskService>();
builder.Services.AddScoped<RecoveryService>();
builder.Services.AddHostedService<MaintenanceWorker>();

var app = builder.Build();

var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
var keyStore = app.Services.GetRequiredService<ServerKeyStore>();
var db = app.Services.GetRequiredService<Db>();
await SchemaInitializer.InitializeAsync(db, schemaPath, itemsSamplePath, keyStore, startupLogger);

app.UseMiddleware<ErrorHandlingMiddleware>();

app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api/game"),
    branch => branch.UseMiddleware<GameSignatureMiddleware>());

var frontendPath = AppPaths.ResolveFrontendPath(contentRoot);
if (frontendPath is not null)
{
    var fileProvider = new PhysicalFileProvider(frontendPath);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
}
else
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}

app.MapItemEndpoints();
app.MapApplicationEndpoints();
app.MapAdminAuthEndpoints();
app.MapAdminApplicationEndpoints();
app.MapAdminChangeEndpoints();
app.MapAdminInventoryEndpoints();
app.MapAdminServerEndpoints();
app.MapAdminSystemEndpoints();
app.MapBotEndpoints();
app.MapOpenApiEndpoints();
app.MapGameEndpoints();

app.MapFallback(async context =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(AppJson.Serialize(new { code = "not_found", message = "接口不存在。" }));
        return;
    }

    var webRoot = frontendPath ?? app.Environment.WebRootPath ?? Path.Combine(contentRoot, "wwwroot");
    var isAdminPath = context.Request.Path == "/admin" ||
                      context.Request.Path == "/admin/" ||
                      context.Request.Path.StartsWithSegments("/admin/");
    var indexPath = Path.Combine(webRoot, isAdminPath ? "admin.html" : "index.html");
    if (File.Exists(indexPath))
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.SendFileAsync(indexPath);
        return;
    }

    context.Response.StatusCode = StatusCodes.Status404NotFound;
    context.Response.ContentType = "application/json; charset=utf-8";
    await context.Response.WriteAsync(AppJson.Serialize(new { code = "not_found", message = "资源不存在。" }));
});

app.Run();

public partial class Program;
