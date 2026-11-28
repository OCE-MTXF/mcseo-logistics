namespace Logistics.Contracts;

public static class ApplicationStatus
{
    public const string PendingApproval = "pending_approval";
    public const string Approved = "approved";
    public const string Dispatched = "dispatched";
    public const string Executing = "executing";
    public const string Completed = "completed";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
    public const string ChangePending = "change_pending";
    public const string Terminating = "terminating";
    public const string Recycling = "recycling";
    public const string Terminated = "terminated";
    public const string ExecutionFailed = "execution_failed";
}

public static class QueueTypes
{
    public const string Transport = "transport";
    public const string Retarget = "retarget";
    public const string Stop = "stop";
    public const string Recovery = "recovery";
    public const string Dispatch = "dispatch";
}

public sealed record ItemDto(
    string Id,
    string NamespaceId,
    string DisplayName,
    string Category,
    bool Obtainable);

public sealed record ItemCatalogResponse(
    IReadOnlyList<ItemDto> Items,
    IReadOnlyList<string> Categories,
    int Total,
    string SourceUrl,
    string SourceRevision);

public sealed record LocationDto(
    string ServerId,
    string Dimension,
    int X,
    int Y,
    int Z,
    string ContainerType,
    string? Label = null);

public sealed record ApplicationCreateRequest(
    string GameId,
    string Requirement,
    string ItemId,
    int Quantity,
    LocationDto Source,
    LocationDto Target,
    string? TargetBlock = null);

public sealed record ApplicationUpdateRequest(
    string GameId,
    LocationDto? Target = null,
    int? Quantity = null,
    string? TargetBlock = null);

public sealed record ChangeRequestDto(
    string Id,
    string ApplicationId,
    LocationDto OldTarget,
    LocationDto NewTarget,
    int OldQuantity,
    int NewQuantity,
    string Status,
    string? RejectReason,
    string RequestedAt,
    string? DecidedAt,
    string? BotConfirmedAt);

public sealed record TerminationRequestDto(
    string Id,
    string ApplicationId,
    string Reason,
    string RequestedByType,
    string Status,
    string Stage,
    string CreatedAt,
    string? DecidedAt);

public sealed record ApplicationDto(
    string Id,
    string GameId,
    string Requirement,
    string ItemId,
    string ItemDisplayName,
    int Quantity,
    LocationDto Source,
    LocationDto Target,
    string? TargetBlock,
    string Status,
    string? PreviousStatus,
    int Version,
    string? RejectReason,
    string CreatedAt,
    string UpdatedAt,
    string? ApprovedAt,
    string? ApprovedBy,
    IReadOnlyList<ApplicationEventDto> Events,
    ChangeRequestDto? ActiveChange,
    TerminationRequestDto? ActiveTermination);

public sealed record ApplicationEventDto(
    long Id,
    string EventType,
    string? FromStatus,
    string? ToStatus,
    string ActorType,
    string ActorId,
    string? DetailsJson,
    string CreatedAt);

public sealed record ApprovalRequest(string? Reason = null);

public sealed record ChangeCreateRequest(
    string GameId,
    LocationDto NewTarget,
    int? NewQuantity,
    string? TargetBlock = null);

public sealed record TerminationCreateRequest(string GameId, string Reason);

public sealed record AdminLoginRequest(string Username, string Password);

public sealed record AdminLoginResponse(
    string Token,
    string CsrfToken,
    string Username,
    DateTimeOffset ExpiresAt);

public sealed record QueueStatsDto(
    IReadOnlyDictionary<string, int> ByStatus,
    IReadOnlyDictionary<string, int> ByType,
    int Total,
    int DeadLetters,
    int Queued);

public sealed record QueueMessageDto(
    string Id,
    string Type,
    int Priority,
    string PartitionKey,
    string? ApplicationId,
    string? TaskId,
    string? ServerId,
    string? SourceJson,
    string? TargetJson,
    string? PayloadJson,
    string Status,
    int Attempts,
    int MaxAttempts,
    string? LastError,
    string CreatedAt,
    string? DeliveredAt,
    string? DeadAt);

public sealed record QueuePublishRequest(
    string Type,
    int Priority,
    string PartitionKey,
    string? ApplicationId,
    string? TaskId,
    string? ServerId,
    object? Source,
    object? Target,
    object? Payload,
    string DedupKey,
    int MaxAttempts = 5);

public sealed record QueuePublishResponse(string Id, string Status, bool Duplicate);

public sealed record QueueClaimRequest(string Consumer, string? ServerId = null);

public sealed record QueueClaimResponse(string Consumer, QueueMessageDto Message);

public sealed record QueueAckRequest(string MessageId, string Consumer, string? Result = null);

public sealed record QueueNackRequest(string MessageId, string Consumer, string Reason, bool Retryable = true);

public sealed record StorageSlotDto(int Slot, string ItemId, int Count);

public sealed record StorageContainerDto(
    int X,
    int Y,
    int Z,
    string ContainerType,
    IReadOnlyList<StorageSlotDto> Slots);

public sealed record GameStorageUploadRequest(
    string ServerId,
    string ScanId,
    string Dimension,
    int ChunkIndex,
    int ChunkCount,
    bool ReplaceContainer,
    IReadOnlyList<StorageContainerDto> Containers);

public sealed record GameStorageUploadResponse(
    string ScanId,
    int AcceptedContainers,
    int AcceptedSlots,
    bool FinalChunk);

public sealed record ContainerScanPosition(int X, int Y, int Z);

public sealed record ContainerScanRecord(
    string ChannelId,
    ContainerScanPosition ContainerPos,
    string ContainerType,
    string ItemId,
    int Quantity,
    bool HasDifferentItems);

public sealed record ContainerScanUploadRequest(
    string ServerId,
    string ScanId,
    string ChannelId,
    string Dimension,
    string? CapturedAt,
    IReadOnlyList<ContainerScanRecord> Records);

public sealed record ContainerScanUploadResponse(
    string ScanId,
    string ChannelId,
    int AcceptedContainers,
    int AcceptedRecords,
    int MixedContainers);

public sealed record ChannelContainerDto(
    string ServerId,
    string ChannelId,
    string Dimension,
    int X,
    int Y,
    int Z,
    string ContainerType,
    int ItemKinds,
    int TotalQuantity,
    bool HasDifferentItems,
    string LastScanId,
    string UpdatedAt);

public sealed record GameHeartbeatRequest(string ServerId, string Version, string? ProjectionFile);

public sealed record GameCommandDto(
    string Id,
    string Type,
    string? PayloadJson,
    string CreatedAt);

public sealed record GameCommandProgressRequest(string Status, string? Message, int? Percent);

public sealed record GameCommandCompleteRequest(bool Success, string? Message, string? ResultJson);

public sealed record BotTaskDto(
    string TaskId,
    string ApplicationId,
    string Type,
    string ServerId,
    LocationDto Source,
    LocationDto Target,
    string? TargetBlock,
    string ItemId,
    int Quantity,
    int? ChangeQuantity,
    string? ChangeId,
    string Status,
    string? BrokerMessageId,
    string CreatedAt,
    object? Payload);

public sealed record BotStatusRequest(string Status, string? Reason = null);

public sealed record BotTargetAckRequest(string ChangeId, bool Accepted, string? Reason = null);

public sealed record MovedItemDto(string ItemId, int Quantity, LocationDto ActualLocation);

public sealed record BotStopReportRequest(
    IReadOnlyList<MovedItemDto> MovedItems,
    string? Note = null);

public sealed record RecoveryCompleteRequest(int RecoveredQuantity, string? Note = null);

public sealed record DiscrepancyDto(
    string Id,
    string ApplicationId,
    string TaskId,
    string ItemId,
    int Quantity,
    string Status,
    string? Resolution,
    string CreatedAt);

public sealed record AlertDto(
    long Id,
    string Level,
    string Code,
    string Message,
    string? ApplicationId,
    string? TaskId,
    bool Acknowledged,
    string CreatedAt);

public sealed record GameServerDto(
    string Id,
    string DisplayName,
    string Status,
    string? LastSeenAt,
    string? KeyPrefix,
    string? KeyStatus);

public sealed record ApiError(string Code, string Message, object? Details = null);

public sealed record ApiEnvelope<T>(T Data);

public static class Dims
{
    public static readonly string[] Known =
    [
        "minecraft:overworld",
        "minecraft:the_nether",
        "minecraft:the_end"
    ];
}
