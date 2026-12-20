using Microsoft.Data.Sqlite;

namespace EasyNetdisk.Server;

public sealed record FileEntry(
    string Id, string? ParentId, string Name, bool IsDir, long Size, string? Hash,
    long Created, long Updated, long? Deleted);

public sealed record FilePage(List<FileEntry> Items, long Total, int Offset, int Limit);

// Keep each request on one consistent snapshot. Writers take the lock before checking names
// and parents so concurrent moves, commits of uploaded files and restores cannot race.
internal sealed partial class Catalog
{
    private readonly SqliteConnection db;
    private readonly SqliteTransaction tx;
    private readonly string owner;
    private readonly long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private Catalog(SqliteConnection db, SqliteTransaction tx, string owner)
        => (this.db, this.tx, this.owner) = (db, tx, owner);

    internal static T Run<T>(Store store, string userId, bool write, Func<Catalog, T> work)
    {
        using var db = store.Open();
        using var tx = db.BeginTransaction(deferred: !write);
        try
        {
            var result = work(new Catalog(db, tx, userId));
            tx.Commit();
            return result;
        }
        catch (SqliteException e) when (e.SqliteExtendedErrorCode == 2067) // SQLITE_CONSTRAINT_UNIQUE
        {
            throw new ApiError(409, "目标目录已有同名文件或文件夹");
        }
    }

    private SqliteCommand Query(string sql, params (string, object?)[] args)
    {
        var command = db.Cmd(sql, args);
        command.Transaction = tx;
        command.Parameters.AddWithValue("$owner", owner);
        return command;
    }

    private const string Columns = "id,parent_id,name,is_dir,size,hash,created,updated,deleted";

    private static FileEntry Entry(SqliteDataReader r) => new(
        r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetBoolean(3),
        r.GetInt64(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetInt64(6), r.GetInt64(7),
        r.IsDBNull(8) ? null : r.GetInt64(8));

    internal FileEntry Get(string id, bool trash = false)
    {
        var scope = trash ? "deleted IS NOT NULL AND trash_id=id" : "deleted IS NULL";
        using var cmd = Query($"SELECT {Columns} FROM nodes WHERE user_id=$owner AND id=$id AND {scope}",
            ("$id", id));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Entry(reader) : throw new ApiError(404, "文件或文件夹不存在");
    }

    private string? DirectoryId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        if (!Get(id).IsDir) throw new ApiError(400, "目标必须是文件夹");
        return id;
    }

    private FilePage Page(string from, string order, int offset, int limit, params (string, object?)[] args)
    {
        if (offset < 0 || limit is < 1 or > 200)
            throw new ApiError(400, "offset 必须非负，limit 必须在 1 到 200 之间");
        using var count = Query($"SELECT count(*) {from}", args);
        long total = (long)count.ExecuteScalar()!;
        using var cmd = Query($"SELECT {Columns} {from} ORDER BY {order} LIMIT $limit OFFSET $offset", args);
        cmd.Parameters.AddWithValue("$limit", limit);
        cmd.Parameters.AddWithValue("$offset", offset);
        using var reader = cmd.ExecuteReader();
        List<FileEntry> items = [];
        while (reader.Read()) items.Add(Entry(reader));
        return new FilePage(items, total, offset, limit);
    }

    internal FilePage List(string? parentId, int offset, int limit) =>
        Page("FROM nodes WHERE user_id=$owner AND deleted IS NULL AND parent_id IS $parent",
            "is_dir DESC, name, id", offset, limit, ("$parent", DirectoryId(parentId)));

    internal FilePage Search(string query, string? parentId, int offset, int limit)
    {
        query = query.Trim();
        if (query.Length is < 1 or > 255 || query.Contains('\0'))
            throw new ApiError(400, "搜索关键字应为 1 到 255 个字符");

        const string from = """
            FROM nodes WHERE user_id=$owner AND deleted IS NULL
            AND instr(lower(name),lower($q)) > 0
            """;
        const string order = "is_dir DESC, name, id";
        if (DirectoryId(parentId) is null) return Page(from, order, offset, limit, ("$q", query));

        // Traverse folders only. A literal substring search treats % and _ as ordinary characters.
        const string scope = """
             AND parent_id IN (
                WITH RECURSIVE folders(id) AS (
                    SELECT $parent
                    UNION
                    SELECT n.id FROM nodes n JOIN folders f ON n.parent_id=f.id
                    WHERE n.user_id=$owner AND n.is_dir=1 AND n.deleted IS NULL
                ) SELECT id FROM folders
            )
            """;
        return Page(from + scope, order, offset, limit, ("$q", query), ("$parent", parentId));
    }
}
