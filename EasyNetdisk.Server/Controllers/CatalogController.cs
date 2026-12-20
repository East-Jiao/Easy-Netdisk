using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

public sealed record NewFolderRequest(string Name, string? ParentId = null);
public sealed record RenameRequest(string Name);

[Route("api")]
[RequestSizeLimit(32 * 1024)]
public sealed class CatalogController(Store store) : ApiController
{
    private T Read<T>(Func<Catalog, T> work) => Catalog.Run(store, UserId, false, work);
    private T Write<T>(Func<Catalog, T> work) => Catalog.Run(store, UserId, true, work);

    [HttpGet("storage")]
    public StorageSummary Storage() => Read(c => c.Storage(store));

    [HttpPost("files/batch")]
    public BatchResult Batch(FileBatch batch) => Write(c => c.Batch(batch, store));

    [HttpDelete("files/{id}")]
    public IActionResult Delete(string id)
    {
        return Write(c =>
        {
            c.Recycle(c.Get(id).Id);
            return NoContent();
        });
    }

    [HttpGet("trash")]
    public FilePage Trash(int offset = 0, int limit = 100) => Read(c => c.Trash(offset, limit));

    [HttpPost("trash/{id}/restore")]
    public FileEntry Restore(string id, string? parentId = null)
        => Write(c => c.Restore(c.Get(id, trash: true), parentId));

    [HttpDelete("trash/{id}")]
    public IActionResult Purge(string id)
    {
        return Write(c =>
        {
            c.Purge(c.Get(id, trash: true).Id);
            return NoContent();
        });
    }

    [HttpDelete("trash")]
    public IActionResult EmptyTrash()
    {
        return Write(c =>
        {
            c.Purge(null);
            return NoContent();
        });
    }

    [HttpGet("files")]
    public FilePage List([FromQuery] string? parentId = null, string? q = null, int offset = 0, int limit = 100)
        => Read(c => string.IsNullOrWhiteSpace(q)
            ? c.List(parentId, offset, limit)
            : c.Search(q, parentId, offset, limit));

    [HttpGet("files/{id}")]
    public FileEntry Get(string id) => Read(c => c.Get(id));

    [HttpPatch("files/{id}")]
    public FileEntry Rename(string id, RenameRequest request)
        => Write(c => c.Rename(id, request.Name));

    [HttpPost("folders")]
    public ActionResult<FileEntry> NewFolder(NewFolderRequest request)
    {
        var folder = Write(c => c.NewFolder(request.ParentId, request.Name));
        return CreatedAtAction(nameof(Get), new { id = folder.Id }, folder);
    }
}
