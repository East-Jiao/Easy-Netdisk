namespace EasyNetdisk.Server;

internal sealed partial class Catalog
{
    internal FilePage Trash(int offset, int limit) =>
        Page("FROM nodes WHERE user_id=$owner AND deleted IS NOT NULL AND trash_id=id",
            "deleted DESC, id", offset, limit);

    internal void Recycle(string id)
    {
        // Skip older tombstones below this path. Their separate trash groups must survive
        // a subsequent restore or purge of an ancestor.
        using var cmd = Query("""
            WITH RECURSIVE tree(id) AS (
                SELECT id FROM nodes WHERE user_id=$owner AND id=$id AND deleted IS NULL
                UNION
                SELECT n.id FROM nodes n JOIN tree t ON n.parent_id=t.id
                WHERE n.user_id=$owner AND n.deleted IS NULL
            )
            UPDATE nodes SET deleted=$now, updated=$now, trash_id=$id
            WHERE user_id=$owner AND id IN (SELECT id FROM tree)
            """, ("$id", id), ("$now", now));
        cmd.ExecuteNonQuery();
    }

    internal FileEntry Restore(FileEntry root, string? parentId)
    {
        var parent = DirectoryId(parentId);
        if (parentId is null && root.ParentId is not null)
        {
            // If the original parent has since been moved to trash or purged, use the root.
            using var find = Query("""
                SELECT id FROM nodes WHERE id=$id AND user_id=$owner AND deleted IS NULL AND is_dir=1
                """, ("$id", root.ParentId));
            parent = find.ExecuteScalar() as string;
        }
        using var cmd = Query("""
            UPDATE nodes SET deleted=NULL, trash_id=NULL, updated=$now,
                parent_id=CASE WHEN id=$id THEN $parent ELSE parent_id END
            WHERE user_id=$owner AND trash_id=$id AND deleted IS NOT NULL
            """, ("$id", root.Id), ("$parent", parent), ("$now", now));
        cmd.ExecuteNonQuery();
        return Get(root.Id);
    }

    internal void Purge(string? groupId)
    {
        // Only metadata is removed here. A blob may be shared with another user or file.
        using var cmd = Query("""
            DELETE FROM nodes WHERE user_id=$owner AND deleted IS NOT NULL
                AND ($group IS NULL OR trash_id=$group)
            """, ("$group", groupId));
        cmd.ExecuteNonQuery();
    }
}
