using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

[Route("api/files")]
public sealed class StreamUploadController(Store store, TransferQueue queue) : ApiController
{
    [HttpPut]
    [DisableRequestSizeLimit]
    public async Task<UploadedFile> Put([FromQuery] string name, [FromQuery] string? parentId,
        [FromQuery] string? transferId, [FromHeader(Name = "X-Content-Sha256")] string? expectedHash)
    {
        long size = Request.ContentLength ?? throw new ApiError(411, "Content-Length required.");
        if (size > store.QuotaBytes) throw new ApiError(507, "Storage quota exceeded.");
        var id = TransferQueue.Id(transferId);
        string title = Store.ValidName(name);
        string? hash = UploadStore.Sha256(expectedHash);
        Response.Headers["X-Transfer-Id"] = id;
        var uploads = new UploadStore(store, UserId);
        using var lease = await queue.AcquireAsync(UserId, id, "upload", title, 0, size, HttpContext.RequestAborted);
        var session = uploads.Start(title, parentId, size, hash, single: true).Session!;
        bool committed = false;
        try
        {
            string actual = await UploadStream.Append(Request.Body, store.TempPath(session.Id), 0,
                size, hash, lease);
            lease.Token.ThrowIfCancellationRequested();
            var file = uploads.Promote(session.Id, actual, single: true);
            committed = true;
            lease.Complete();
            return file;
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            // A canceled body read cannot safely be drained or reused by Kestrel.
            HttpContext.Abort();
            throw;
        }
        finally
        {
            if (!committed) uploads.Remove(session.Id, single: true);
        }
    }
}
