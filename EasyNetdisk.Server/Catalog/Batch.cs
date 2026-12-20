using System.Text.Json;

namespace EasyNetdisk.Server;

public sealed record FileBatch(string Action, string[] Ids, string? ParentId = null);
public sealed record BatchResult(string[] Ids);

internal sealed partial class Catalog
{
    internal BatchResult Batch(FileBatch input, Store store)
    {
        if (input.Action is not ("move" or "copy" or "delete" or "restore" or "purge"))
            throw new ApiError(400, "批量操作类型不支持");
        if (input.Ids is not { Length: >= 1 and <= 100 } ids ||
            ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 128) ||
            ids.Distinct().Count() != ids.Length)
            throw new ApiError(400, "请传入 1 到 100 个不同的有效 ID");

        var trash = input.Action is "restore" or "purge";
        var entries = ids.Select(id => Get(id, trash)).ToArray();
        var destination = input.Action is "move" or "copy" ? DirectoryId(input.ParentId) : null;
        if (!trash) CheckSelection(ids, destination);
        if (input.Action == "copy") return Copy(ids, destination, store);

        foreach (var entry in entries)
        {
            switch (input.Action)
            {
                case "move": Move(entry.Id, destination); break;
                case "delete": Recycle(entry.Id); break;
                case "restore": Restore(entry, input.ParentId); break;
                case "purge": Purge(entry.Id); break;
            }
        }
        return new(ids);
    }

    private BatchResult Copy(string[] ids, string? destination, Store store)
    {
        // Cloning metadata reuses immutable blobs, but every new reference consumes quota.
        // Bound the amount of metadata materialized by a single writer on a small server.
        const int maxNodes = 5000;
        using var cmd = Query($"""
            WITH RECURSIVE tree(id) AS (
                SELECT value FROM json_each($ids)
                UNION
                SELECT n.id FROM nodes n JOIN tree t ON n.parent_id=t.id
                WHERE n.user_id=$owner AND n.deleted IS NULL
                LIMIT $bound
            )
            SELECT {Columns} FROM nodes WHERE user_id=$owner AND id IN (SELECT id FROM tree)
            """, ("$ids", JsonSerializer.Serialize(ids)), ("$bound", maxNodes + 1));
        List<FileEntry> tree = [];
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read()) tree.Add(Entry(reader));
        }
        if (tree.Count > maxNodes) throw new ApiError(413, "单次复制最多包含 5000 个文件和文件夹");
        if (tree.Sum(entry => entry.Size) > Storage(store).AvailableBytes)
            throw new ApiError(507, "存储空间不足");

        var copies = tree.ToDictionary(entry => entry.Id, _ => Guid.NewGuid().ToString("N"));
        foreach (var entry in tree)
        {
            var parent = entry.ParentId is not null && copies.TryGetValue(entry.ParentId, out var mapped)
                ? mapped : destination;
            Insert(entry with { Id = copies[entry.Id], ParentId = parent, Created = now, Updated = now });
        }
        return new(ids.Select(id => copies[id]).ToArray());
    }

    // Walk upwards instead of scanning arbitrarily large subtrees. The destination itself
    // is included, so moving a folder into itself or a descendant always fails.
    private void CheckSelection(string[] ids, string? destination)
    {
        using var cmd = Query("""
            WITH RECURSIVE selected(id) AS (SELECT value FROM json_each($ids)),
            ancestors(id) AS (
                SELECT $destination
                UNION
                SELECT parent_id FROM nodes WHERE user_id=$owner AND id IN (SELECT id FROM selected)
                UNION
                SELECT n.parent_id FROM nodes n JOIN ancestors a ON n.id=a.id
                WHERE n.user_id=$owner
            )
            SELECT 1 FROM ancestors JOIN selected USING (id) LIMIT 1
            """, ("$destination", destination), ("$ids", JsonSerializer.Serialize(ids)));
        if (cmd.ExecuteScalar() is not null)
            throw new ApiError(409, "不能同时选择祖先与子项，目标目录也不能位于选中的目录内");
    }

    private void Move(string id, string? destination)
    {
        using var cmd = Query("""
            UPDATE nodes SET parent_id=$destination, updated=$now
            WHERE user_id=$owner AND id=$id AND deleted IS NULL
            """, ("$id", id), ("$destination", destination), ("$now", now));
        cmd.ExecuteNonQuery();
    }
}
