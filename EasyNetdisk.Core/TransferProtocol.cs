using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace EasyNetdisk.Core;

public sealed partial class DiskClient
{
    // Keep a queue tied to the credentials used when it was constructed, even if the UI signs in again.
    internal DiskClient PinSession() => new(Origin, _token);

    internal Task<UploadResult> StartUpload(TransferTask job, CancellationToken ct)
    {
        var body = new UploadBody(job.Name, job.ParentId, job.Size, job.Hash!);
        return Call(HttpMethod.Post, "uploads", Json.UploadResult, ct, Body(body, Json.UploadBody));
    }

    internal Task<UploadResult> UploadInfo(string id, CancellationToken ct) =>
        Call(HttpMethod.Get, "uploads/" + Key(id), Json.UploadResult, ct);

    internal Task<UploadResult> Append(string id, long offset, byte[] buffer, int count, CancellationToken ct)
    {
        var part = new ByteArrayContent(buffer, 0, count);
        part.Headers.ContentType = new("application/octet-stream");
        part.Headers.Add("X-Chunk-Sha256", Convert.ToHexStringLower(SHA256.HashData(buffer.AsSpan(0, count))));
        return Call(HttpMethod.Put, $"uploads/{Key(id)}?offset={offset}", Json.UploadResult, ct, part);
    }

    internal Task<UploadResult> CompleteUpload(string id, CancellationToken ct) =>
        Call(HttpMethod.Post, $"uploads/{Key(id)}/complete", Json.UploadResult, ct);

    internal async Task Control(string id, string action, CancellationToken ct)
    {
        bool cancel = action == "cancel";
        string path = "transfers/" + Key(id) + (cancel ? "" : "/" + action);
        using var req = new HttpRequestMessage(cancel ? HttpMethod.Delete : HttpMethod.Post, path);
        try
        {
            using var response = await Send(req, ct).ConfigureAwait(false);
        }
        catch (DiskException ex) when (ex.StatusCode == 404)
        {
            // Volatile transfer history is not guaranteed across server restarts.
        }
    }

    /// <summary>Only append a response that matches both the selected object and requested byte interval.</summary>
    internal async Task FetchPart(TransferTask job, FileStream target, Action<long> progress, CancellationToken ct)
    {
        long offset = target.Position;
        long end = offset + Math.Min(8 * 1024 * 1024, job.Size - offset) - 1;
        var etag = new EntityTagHeaderValue($"\"{job.Hash}\"");
        var path = $"files/{Key(job.FileId!)}/download?transferId={Key(job.Id)}";
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Range = new(offset, end);
        req.Headers.IfRange = new(etag);
        using var response = await Send(req, ct).ConfigureAwait(false);
        if (response.Headers.ETag?.Tag != etag.Tag || response.Headers.ETag.IsWeak)
            throw new DiskException("远端文件版本已更改，请刷新目录后重新下载。", 412);

        var headers = response.Content.Headers;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = headers.ContentRange;
            if (range?.Unit != "bytes" || range.From != offset || range.To != end ||
                range.Length != job.Size || headers.ContentLength != end - offset + 1)
                throw new DiskException("服务器返回了错误的下载区间，续传已停止。", 416);
        }
        else if (response.StatusCode == HttpStatusCode.OK && headers.ContentLength == job.Size)
        {
            // If an intermediary dropped Range, discard the incomplete copy and consume the full file.
            target.SetLength(0);
            target.Position = 0;
            end = job.Size - 1;
        }
        else throw new DiskException("服务器没有返回可用的下载分片。", 416);

        using var readToken = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        while (target.Position <= end)
        {
            readToken.CancelAfter(TimeSpan.FromMinutes(2));
            int want = (int)Math.Min(buffer.Length, end - target.Position + 1);
            int n;
            try
            {
                n = await input.ReadAsync(buffer.AsMemory(0, want), readToken.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new DiskException("下载等待超时。", 408, ex);
            }
            catch (IOException ex)
            {
                throw new DiskException("下载连接已断开。", 0, ex);
            }
            if (n == 0) throw new DiskException("下载在传输结束前中断。");
            await target.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            progress(target.Position);
        }
        await target.FlushAsync(ct).ConfigureAwait(false);
    }
}
