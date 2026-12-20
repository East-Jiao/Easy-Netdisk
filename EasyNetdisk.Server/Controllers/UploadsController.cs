using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

public sealed record StartUpload(string Name, long? Size, string? ParentId, string? Hash);

[Route("api/uploads")]
public sealed class UploadsController(Store store, TransferQueue queue) : ApiController
{
    private const int MaxPartBytes = 16 * 1024 * 1024;
    private UploadStore Uploads => new(store, UserId);

    [HttpPost]
    [RequestSizeLimit(8192)]
    public IActionResult Start([FromBody] StartUpload form)
    {
        var (session, file) = Uploads.Start(form.Name, form.ParentId,
            form.Size ?? throw new ApiError(400, "Size is required."), form.Hash, single: false);
        return file == null ? Ok(session) : Ok(file);
    }

    [HttpGet]
    public List<UploadSession> List() => Uploads.List();

    [HttpGet("{id}")]
    public UploadSession Get(string id) => Uploads.Get(id);

    [HttpPut("{id}")]
    [RequestSizeLimit(MaxPartBytes)]
    public async Task<UploadSession> Append(string id, [FromQuery] long? offset,
        [FromHeader(Name = "X-Chunk-Sha256")] string? expectedHash)
    {
        var uploads = Uploads;
        var session = uploads.Get(id, writable: true);
        if (!offset.HasValue) throw new ApiError(400, "Part offset is required.");
        var size = Request.ContentLength ?? throw new ApiError(411, "Content-Length required.");
        if (size > MaxPartBytes) throw new ApiError(413, "Maximum part size is 16 MiB.");
        if (size <= 0) throw new ApiError(400, "Empty part.");
        var digest = UploadStore.Sha256(expectedHash);

        using var lease = await queue.AcquireAsync(UserId, id, "upload", session.Name, session.Offset,
            session.Size, HttpContext.RequestAborted);
        try
        {
            // A pause, cancel, or previously running write may have won while this request waited.
            session = uploads.Get(id, writable: true);
            if (offset != session.Offset) throw new ApiError(409, "Wrong offset. Query the upload again.");
            if (size > session.Size - session.Offset) throw new ApiError(400, "Part exceeds declared size.");
            await UploadStream.Append(Request.Body, store.TempPath(id), session.Offset, size, digest, lease);
            lease.Token.ThrowIfCancellationRequested();
            var result = uploads.Advance(session, session.Offset + size);
            lease.Complete();
            return result;
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            // Discard the incomplete request. The client resumes from GET /api/uploads/{id}.
            HttpContext.Abort();
            throw;
        }
        catch (FileNotFoundException) { throw new ApiError(404, "Staged upload no longer exists."); }
    }

    [HttpPost("{id}/complete")]
    public async Task<UploadedFile> Finish(string id, [FromHeader(Name = "X-Content-Sha256")] string? expectedHash)
    {
        var uploads = Uploads;
        var session = uploads.Get(id, writable: true);
        var digest = UploadStore.Sha256(expectedHash);
        if (session.Offset != session.Size) throw new ApiError(409, "Upload is incomplete.");

        using var lease = await queue.AcquireAsync(UserId, id, "verify", session.Name, session.Offset,
            session.Size, HttpContext.RequestAborted);
        try
        {
            uploads.Get(id, writable: true);
            var actual = await UploadStream.Digest(store.TempPath(id), lease.Token);
            if (digest != null && digest != actual) throw new ApiError(422, "SHA-256 mismatch.");
            lease.Token.ThrowIfCancellationRequested();
            var file = uploads.Promote(id, actual, single: false);
            lease.Complete();
            return file;
        }
        catch (OperationCanceledException) when (!HttpContext.RequestAborted.IsCancellationRequested)
        {
            throw new ApiError(409, "Verification was stopped.");
        }
        catch (FileNotFoundException) { throw new ApiError(404, "Staged upload no longer exists."); }
    }

    [HttpDelete("{id}")]
    public IActionResult Cancel(string id)
    {
        if (!Uploads.Remove(id, single: false)) throw new ApiError(404, "Upload not found.");
        queue.Stop(UserId, id, pause: false);
        return NoContent();
    }
}
