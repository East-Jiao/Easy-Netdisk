using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

[Route("api")]
public sealed class CatalogController(Store store) : ApiController
{
    private T Read<T>(Func<Catalog, T> work) => Catalog.Run(store, UserId, false, work);
    private T Write<T>(Func<Catalog, T> work) => Catalog.Run(store, UserId, true, work);

    [HttpGet("files")]
    public FilePage List([FromQuery] string? parentId = null, string? q = null, int offset = 0, int limit = 100)
        => Read(c => string.IsNullOrWhiteSpace(q)
            ? c.List(parentId, offset, limit)
            : c.Search(q, parentId, offset, limit));

    [HttpGet("files/{id}")]
    public FileEntry Get(string id) => Read(c => c.Get(id));
}
