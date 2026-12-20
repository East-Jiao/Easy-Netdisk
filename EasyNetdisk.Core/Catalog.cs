using System.Security.Cryptography;

namespace EasyNetdisk.Core;

public sealed partial class DiskClient
{
    public Task<FilePage> ListAsync(string? parentId = null, string? q = null, int offset = 0,
        int limit = 100, CancellationToken ct = default)
    {
        string path = $"files?offset={offset}&limit={limit}";
        if (!string.IsNullOrEmpty(parentId)) path += "&parentId=" + Escape(parentId);
        if (!string.IsNullOrWhiteSpace(q)) path += "&q=" + Escape(q);
        return Call(HttpMethod.Get, path, Json.FilePage, ct);
    }

    public Task<FileEntry> GetAsync(string id, CancellationToken ct = default) =>
        Call(HttpMethod.Get, "files/" + Key(id), Json.FileEntry, ct);

    public Task<FileEntry> CreateFolderAsync(string name, string? parentId = null, CancellationToken ct = default) =>
        Call(HttpMethod.Post, "folders", Json.FileEntry, ct, Body(new(name, parentId), Json.FolderBody));

    public Task<FileEntry> RenameAsync(string id, string name, CancellationToken ct = default) =>
        Call(HttpMethod.Patch, "files/" + Key(id), Json.FileEntry, ct, Body(new(name), Json.FolderBody));

    public Task DeleteAsync(string id, CancellationToken ct = default) =>
        Empty(HttpMethod.Delete, "files/" + Key(id), ct);

    public async Task<string[]> BatchAsync(string action, IEnumerable<string> ids, string? parentId = null,
        CancellationToken ct = default)
    {
        var body = new BatchBody(action, ids.ToArray(), parentId);
        return (await Call(HttpMethod.Post, "files/batch", Json.BatchResult, ct,
            Body(body, Json.BatchBody)).ConfigureAwait(false)).Ids;
    }

    public Task<FilePage> TrashAsync(int offset = 0, int limit = 100, CancellationToken ct = default) =>
        Call(HttpMethod.Get, $"trash?offset={offset}&limit={limit}", Json.FilePage, ct);

    public Task<FileEntry> RestoreAsync(string id, string? parentId = null, CancellationToken ct = default) =>
        Call(HttpMethod.Post, "trash/" + Key(id) + "/restore" +
            (parentId == null ? "" : "?parentId=" + Escape(parentId)), Json.FileEntry, ct);

    public Task PurgeAsync(string id, CancellationToken ct = default) =>
        Empty(HttpMethod.Delete, "trash/" + Key(id), ct);

    public Task EmptyTrashAsync(CancellationToken ct = default) =>
        Empty(HttpMethod.Delete, "trash", ct);

    public Task<StorageSummary> StorageAsync(CancellationToken ct = default) =>
        Call(HttpMethod.Get, "storage", Json.StorageSummary, ct);

    public async Task<bool> VerifyAsync(string id, CancellationToken ct = default)
    {
        var report = await Call(HttpMethod.Post, "files/" + Key(id) + "/verify", Json.Verification, ct)
            .ConfigureAwait(false);
        return report.Valid == true && report.ActualHash == report.Hash;
    }

    public async Task<byte[]> PreviewAsync(string id, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "files/" + Key(id) + "/preview");
        using var response = await Send(req, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentType?.MediaType is not
            ("image/jpeg" or "image/png" or "image/gif" or "image/webp"))
            throw new DiskException("服务器没有返回支持的图片。", 415);
        var data = await ReadBounded(response.Content, MaxImage, ct).ConfigureAwait(false);
        if (response.Headers.ETag?.Tag != $"\"{Convert.ToHexStringLower(SHA256.HashData(data))}\"")
            throw new DiskException("预览图片完整性校验失败。", 422);
        return data;
    }
}
