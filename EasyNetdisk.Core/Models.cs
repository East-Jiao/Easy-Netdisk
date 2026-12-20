using System.Text.Json.Serialization;

namespace EasyNetdisk.Core;

public sealed class DiskException(string message, int statusCode = 0, Exception? inner = null)
    : Exception(message, inner)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record SessionInfo(string UserId, string Username, string Token)
{
    public override string ToString() => Username;
}
public sealed record UserInfo(string UserId, string Username);
public sealed record FileEntry(string Id, string? ParentId, string Name, bool IsDir, long Size,
    string? Hash, long Created, long Updated, long? Deleted = null);
public sealed record FilePage(List<FileEntry> Items, long Total, int Offset, int Limit);
public sealed record StorageSummary(long QuotaBytes, long AvailableBytes, long ActiveBytes, long TrashBytes,
    long UploadBytes, long Files, long Folders)
{
    public long UsedBytes => ActiveBytes + TrashBytes + UploadBytes;
}

public enum TransferState
{
    Queued, Hashing, Running, Verifying, Paused, Completed, Failed, Canceled
}

/// <summary>An immutable, point-in-time view of a local job. All byte counts are absolute.</summary>
public sealed record TransferTask(string Id, string Name, string LocalPath, bool IsUpload, long Size,
    long Created, string? ParentId = null, string? FileId = null, string? Hash = null,
    TransferState State = TransferState.Queued, long Offset = 0, bool Instant = false,
    string? Error = null, double BytesPerSecond = 0, string? UploadId = null)
{
    [JsonIgnore]
    public double Progress => Size > 0 ? Math.Clamp((double)Offset / Size, 0, 1) :
        State == TransferState.Completed ? 1 : 0;
}

internal sealed record Credentials(string Username, string Password, string? InviteCode);
internal sealed record ChangePassword(string CurrentPassword, string NewPassword);
internal sealed record FolderBody(string Name, string? ParentId = null);
internal sealed record BatchBody(string Action, string[] Ids, string? ParentId);
internal sealed record BatchResult(string[] Ids);
internal sealed record Verification(bool? Valid, string Hash, string ActualHash);
internal sealed record UploadBody(string Name, string? ParentId, long Size, string Hash);
internal sealed record UploadResult(string Id, string Name, long Size, string? Hash,
    long Offset = 0, bool Paused = false, bool Instant = false, string? ParentId = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(SessionInfo))]
[JsonSerializable(typeof(UserInfo))]
[JsonSerializable(typeof(FileEntry))]
[JsonSerializable(typeof(FilePage))]
[JsonSerializable(typeof(StorageSummary))]
[JsonSerializable(typeof(Credentials))]
[JsonSerializable(typeof(ChangePassword))]
[JsonSerializable(typeof(FolderBody))]
[JsonSerializable(typeof(BatchBody))]
[JsonSerializable(typeof(BatchResult))]
[JsonSerializable(typeof(Verification))]
[JsonSerializable(typeof(UploadBody))]
[JsonSerializable(typeof(UploadResult))]
[JsonSerializable(typeof(UploadResult[]))]
[JsonSerializable(typeof(TransferTask[]))]
internal partial class WireJson : JsonSerializerContext;
