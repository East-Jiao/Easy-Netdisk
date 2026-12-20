namespace EasyNetdisk.Server;

internal sealed partial class Catalog
{
    internal FileEntry Rename(string id, string? name)
    {
        using var cmd = Query("""
            UPDATE nodes SET name=$name, updated=$now
            WHERE user_id=$owner AND id=$id AND deleted IS NULL
            """, ("$name", Store.ValidName(name)), ("$now", now), ("$id", id));
        if (cmd.ExecuteNonQuery() != 1) throw new ApiError(404, "文件或文件夹不存在");
        return Get(id);
    }

    internal FileEntry NewFolder(string? parentId, string? name)
    {
        var entry = new FileEntry(Guid.NewGuid().ToString("N"), DirectoryId(parentId),
            Store.ValidName(name), true, 0, null, now, now, null);
        Insert(entry);
        return entry;
    }

    private void Insert(FileEntry entry)
    {
        using var cmd = Query("""
            INSERT INTO nodes (id,user_id,parent_id,name,is_dir,size,hash,created,updated)
            VALUES ($id,$owner,$parent,$name,$dir,$size,$hash,$now,$now)
            """,
            ("$id", entry.Id), ("$parent", entry.ParentId), ("$name", entry.Name),
            ("$dir", entry.IsDir), ("$size", entry.Size), ("$hash", entry.Hash), ("$now", now));
        cmd.ExecuteNonQuery();
    }
}
