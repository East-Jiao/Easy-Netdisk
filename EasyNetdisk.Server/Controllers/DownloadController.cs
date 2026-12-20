using System.Buffers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace EasyNetdisk.Server;

[Route("api/files/{id}")]
public sealed partial class DownloadController(Store store, TransferQueue queue) : ApiController
{
    private record Item(string Name, long Size, string Hash);

    private Item Find(string id)
    {
        using var db = store.Open();
        using var cmd = db.Cmd("""
            SELECT name,size,hash FROM nodes
            WHERE id=$id AND user_id=$u AND deleted IS NULL AND is_dir=0
            """, ("$id", id), ("$u", UserId));
        using var row = cmd.ExecuteReader();
        return row.Read() ? new(row.GetString(0), row.GetInt64(1), row.GetString(2))
            : throw new ApiError(404, "文件不存在");
    }

    private FileStream Open(Item item)
    {
        try
        {
            return new FileStream(store.BlobPath(item.Hash), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (FileNotFoundException) { throw new ApiError(410, "文件内容缺失"); }
    }

    [HttpGet("download"), HttpHead("download")]
    public Task Download(string id, string? transferId) => Send(id, transferId, false);

    // One request represents one contiguous segment. Parallel clients use distinct transfer IDs.
    private async Task Send(string id, string? transferId, bool preview)
    {
        var item = Find(id);
        var task = TransferQueue.Id(transferId);
        var tag = $"\"{item.Hash}\"";
        var h = Response.Headers;
        h.ETag = tag;
        h.AcceptRanges = "bytes";
        h["X-Content-Sha256"] = item.Hash;
        h["X-Transfer-Id"] = task;
        long start = 0, end = item.Size - 1;
        var request = Request.Headers;
        if (request.ContainsKey("Range") && (!request.ContainsKey("If-Range") || request.IfRange == tag))
        {
            if (!RangeHeaderValue.TryParse(request.Range.ToString(), out var range) ||
                !range.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                range.Ranges.Count != 1 || !Resolve(range.Ranges.Single(), item.Size, out start, out end))
            {
                h.ContentRange = $"bytes */{item.Size}";
                Response.StatusCode = 416;
                return;
            }
            Response.StatusCode = 206;
            h.ContentRange = $"bytes {start}-{end}/{item.Size}";
        }
        using var lease = await queue.AcquireAsync(UserId, task, "download", item.Name, start,
            item.Size, HttpContext.RequestAborted);
        Find(id); // Recheck deletion after waiting for a slot.
        await using var file = Open(item);
        if (file.Length != item.Size) throw new ApiError(409, "文件大小异常");
        var disposition = new ContentDispositionHeaderValue(preview ? "inline" : "attachment");
        disposition.SetHttpFileName(item.Name);
        h.ContentDisposition = disposition.ToString();
        Response.ContentType = preview ? await DetectImage(file, lease.Token) : "application/octet-stream";
        if (preview) h.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.ContentLength = end - start + 1;
        if (HttpMethods.IsHead(Request.Method)) { lease.Complete(); return; }
        file.Position = start;
        var bytes = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (start <= end)
            {
                var length = (int)Math.Min(bytes.Length, end - start + 1);
                int n = await file.ReadAsync(bytes.AsMemory(0, length), lease.Token);
                if (n == 0) throw new EndOfStreamException();
                await Response.Body.WriteAsync(bytes.AsMemory(0, n), lease.Token);
                lease.Report(start += n);
            }
            lease.Complete();
        }
        catch (OperationCanceledException) { HttpContext.Abort(); }
        finally { ArrayPool<byte>.Shared.Return(bytes); }
    }

    private static bool Resolve(RangeItemHeaderValue part, long size, out long start, out long end)
    {
        start = part.From ?? Math.Max(0, size - part.To!.Value);
        end = part.From == null ? size - 1 : Math.Min(part.To ?? size - 1, size - 1);
        return start <= end;
    }
}
