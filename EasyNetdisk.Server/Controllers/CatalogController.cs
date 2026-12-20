using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

public sealed record NewFolderRequest(string Name, string? ParentId = null);
public sealed record RenameRequest(string Name);

[Route("api")]
public sealed class CatalogController(Store store) : ApiController
{
    private T Read<T>(Func<Catalog, T> work) => Catalog.Run(store, UserId, false, work);
    private T Write<T>(Func<Catalog, T> work) => Catalog.Run(store, UserId, true, work);

    [HttpGet("storage")]
    public StorageSummary Storage() => Read(c => c.Storage(store));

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
