using Logistics.Api.Data;
using Logistics.Api.Infrastructure;
using Logistics.Api.Services;
using Logistics.Contracts;
using Microsoft.Data.Sqlite;

namespace Logistics.Tests;

public class ApplicationServiceListTests : IAsyncLifetime
{
    private const string Player = "test-player";
    private const string OtherPlayer = "other-test-player";
    private const string OlderApplication = "app-older";
    private const string NewerApplication = "app-newer";
    private const string OtherApplication = "app-other";
    private const string PendingApplication = "app-pending";
    private const string CatalogItemId = "  Minecraft:stone  ";
    private const string MissingItemId = "minecraft:unlisted_test_item";
    private static readonly LocationDto Source = new("test-server", "overworld", 0, 64, 0, "chest");
    private static readonly LocationDto Target = new("test-server", "overworld", 10, 64, 20, "barrel");

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("logistics-list-tests-");
    private SqliteConnection _connection = null!;
    private ApplicationService _service = null!;

    public async Task InitializeAsync()
    {
        var db = new Db(Path.Combine(_directory.FullName, "test.db"));
        _connection = await db.OpenAsync();
        _service = new ApplicationService(db);

        var schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "schema.sql"));
        await DbUtil.ExecuteAsync(_connection, schema);
        await InsertApplicationAsync(OlderApplication, Player, ApplicationStatus.Approved, MissingItemId, "2025-01-01T08:00:00.000Z");
        await InsertApplicationAsync(NewerApplication, Player, ApplicationStatus.Approved, CatalogItemId, "2025-01-01T11:00:00.000Z");
        await InsertApplicationAsync(OtherApplication, OtherPlayer, ApplicationStatus.Approved, "stone", "2025-01-01T10:00:00.000Z");
        await InsertApplicationAsync(PendingApplication, Player, ApplicationStatus.PendingApproval, "stone", "2025-01-01T09:00:00.000Z");

        await DbUtil.ExecuteAsync(_connection,
            """
            INSERT INTO items(item_key, namespace_id, display_name, category, updated_at)
            VALUES ('stone', 'minecraft:stone', 'Fixture Stone', 'building', '2025-01-01T00:00:00.000Z');

            INSERT INTO application_events(application_id, event_type, to_status, actor_type, actor_id, created_at)
            SELECT id, 'submitted', $status, 'game', game_id, created_at FROM applications;
            """,
            null, ("$status", ApplicationStatus.PendingApproval));
    }

    public async Task DisposeAsync()
    {
        if (_connection is not null)
        {
            SqliteConnection.ClearPool(_connection);
            await _connection.DisposeAsync();
        }
        foreach (var file in _directory.EnumerateFiles()) file.Delete();
        _directory.Delete();
    }

    [Theory]
    [InlineData(false, Player, ApplicationStatus.Approved, NewerApplication, OlderApplication)]
    [InlineData(true, "", ApplicationStatus.Approved, NewerApplication, OtherApplication, OlderApplication)]
    [InlineData(true, Player, ApplicationStatus.Approved, NewerApplication, OlderApplication)]
    [InlineData(false, Player, null, NewerApplication, PendingApplication, OlderApplication)]
    [InlineData(true, "", ApplicationStatus.PendingApproval, PendingApplication)]
    public async Task ListAsync_FiltersByStatusAndPlayerScope(bool admin, string gameId, string? status, params string[] expectedIds)
    {
        var applications = await _service.ListAsync(gameId, status, admin);

        Assert.Equal(expectedIds, applications.Select(application => application.Id));
    }

    [Fact]
    public async Task ListAsync_ProjectsMostRecentActiveRequestsPerApplication()
    {
        const string olderAt = "2025-01-02T08:00:00.000Z";
        const string latestActiveAt = "2025-01-02T09:00:00.000Z";
        const string inactiveAt = "2025-01-02T10:00:00.000Z";
        const string otherActiveAt = "2025-01-02T11:00:00.000Z";
        var newTarget = Target with { X = 30 };

        await DbUtil.ExecuteAsync(_connection,
            """
            INSERT INTO change_requests(id, application_id, old_target_json, new_target_json, old_quantity, new_quantity,
                                        status, requested_by, requested_at)
            VALUES ('change-latest', $newer, $target, $newTarget, 10, 20, 'awaiting_bot', $player, $latestActiveAt),
                   ('change-older', $newer, $target, $newTarget, 10, 15, 'pending', $player, $olderAt),
                   ('change-rejected', $newer, $target, $newTarget, 10, 25, 'rejected', $player, $inactiveAt),
                   ('change-other', $other, $target, $newTarget, 10, 30, 'pending', $otherPlayer, $otherActiveAt);

            INSERT INTO termination_requests(id, application_id, reason, requested_by_type, requested_by, status, stage, created_at)
            VALUES ('termination-latest', $newer, 'Cancel delivery', 'admin', 'test-admin', 'approved', 'stopping', $latestActiveAt),
                   ('termination-older', $newer, 'Older request', 'game', $player, 'pending', 'pending', $olderAt),
                   ('termination-completed', $newer, 'Completed request', 'game', $player, 'approved', 'completed', $inactiveAt),
                   ('termination-rejected', $newer, 'Rejected request', 'game', $player, 'rejected', 'pending', $inactiveAt),
                   ('termination-other', $older, 'Cancel older delivery', 'game', $player, 'pending', 'pending', $otherActiveAt);
            """,
            null, ("$newer", NewerApplication), ("$older", OlderApplication), ("$other", OtherApplication),
            ("$player", Player), ("$otherPlayer", OtherPlayer),
            ("$target", AppJson.Serialize(Target)), ("$newTarget", AppJson.Serialize(newTarget)),
            ("$olderAt", olderAt), ("$latestActiveAt", latestActiveAt), ("$inactiveAt", inactiveAt), ("$otherActiveAt", otherActiveAt));

        var applications = (await _service.ListAsync(string.Empty, admin: true)).ToDictionary(application => application.Id);
        var application = applications[NewerApplication];

        Assert.Equal(new ChangeRequestDto("change-latest", NewerApplication, Target, newTarget, 10, 20,
            "awaiting_bot", null, latestActiveAt, null, null), application.ActiveChange);
        Assert.Equal(new TerminationRequestDto("termination-latest", NewerApplication, "Cancel delivery", "admin",
            "approved", "stopping", latestActiveAt, null), application.ActiveTermination);
        Assert.Equal("change-other", applications[OtherApplication].ActiveChange?.Id);
        Assert.Null(applications[OtherApplication].ActiveTermination);
        Assert.Null(applications[OlderApplication].ActiveChange);
        Assert.Equal("termination-other", applications[OlderApplication].ActiveTermination?.Id);
        Assert.Null(applications[PendingApplication].ActiveChange);
        Assert.Null(applications[PendingApplication].ActiveTermination);
    }

    [Fact]
    public async Task ListAsync_UsesCatalogDisplayNameAndFallsBackToStoredItemId()
    {
        var applications = await _service.ListAsync(Player, ApplicationStatus.Approved);

        var catalogItem = Assert.Single(applications, application => application.Id == NewerApplication);
        Assert.Equal(CatalogItemId, catalogItem.ItemId);
        Assert.Equal("Fixture Stone", catalogItem.ItemDisplayName);
        var missingItem = Assert.Single(applications, application => application.Id == OlderApplication);
        Assert.Equal(MissingItemId, missingItem.ItemId);
        Assert.Equal(MissingItemId, missingItem.ItemDisplayName);
    }

    [Theory]
    [InlineData(false, Player)]
    [InlineData(true, "")]
    public async Task ListAsync_OmitsEventsEvenWhenApplicationHasHistory(bool admin, string gameId)
    {
        var detail = await _service.GetAsync(NewerApplication, Player);
        Assert.Equal("submitted", Assert.Single(detail.Events).EventType);

        var applications = await _service.ListAsync(gameId, admin: admin);

        Assert.Contains(applications, application => application.Id == detail.Id);
        Assert.All(applications, application => Assert.Empty(application.Events));
    }

    private Task<int> InsertApplicationAsync(string id, string gameId, string status, string itemId, string createdAt) =>
        DbUtil.ExecuteAsync(_connection,
            """
            INSERT INTO applications(id, game_id, requirement, item_id, quantity, source_json, target_json, status, created_at, updated_at)
            VALUES ($id, $gameId, 'Test delivery', $itemId, 10, $source, $target, $status, $createdAt, $createdAt)
            """,
            null, ("$id", id), ("$gameId", gameId), ("$itemId", itemId), ("$source", AppJson.Serialize(Source)),
            ("$target", AppJson.Serialize(Target)), ("$status", status), ("$createdAt", createdAt));
}
