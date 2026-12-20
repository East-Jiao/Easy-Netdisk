using Microsoft.Data.Sqlite;

namespace EasyNetdisk.Server;

public sealed record UploadSession(string Id, string? ParentId, string Name, long Size,
    string? Hash, long Offset, long Updated, bool Paused, bool Instant = false);

public sealed record UploadedFile(string Id, string? ParentId, string Name, long Size,
    string Hash, long Created, long Updated, bool IsDir = false, bool Instant = false);

/// <summary>
/// A row in uploads reserves logical quota. Files are created and promoted only under a
/// short SQLite write transaction shared with the garbage collector. HTTP never holds it.
/// </summary>
internal sealed class UploadStore(Store store, string userId)
{
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static string? Sha256(string? hash)
    {
        if (hash == null) return null;
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit))
            throw new ApiError(400, "SHA-256 must be 64 hexadecimal characters.");
        return hash.ToLowerInvariant();
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string, object?)[] args)
    {
        var cmd = db.Cmd(sql, args);
        cmd.Transaction = tx;
        return cmd;
    }

    private void CheckDestination(SqliteConnection db, SqliteTransaction tx, UploadSession upload)
    {
        if (upload.ParentId != null)
        {
            using var dir = Command(db, tx, """
                SELECT 1 FROM nodes WHERE id=$p AND user_id=$u AND is_dir=1 AND deleted IS NULL
                """, ("$p", upload.ParentId), ("$u", userId));
            if (dir.ExecuteScalar() == null) throw new ApiError(404, "Folder not found.");
        }

        using var collision = Command(db, tx, """
            SELECT 1 FROM nodes WHERE user_id=$u AND parent_id IS $p AND name=$n AND deleted IS NULL
            """, ("$u", userId), ("$p", upload.ParentId), ("$n", upload.Name));
        if (collision.ExecuteScalar() != null) throw new ApiError(409, "Name already in use.");
    }

    private void CheckQuota(SqliteConnection db, SqliteTransaction tx, long size, bool instant)
    {
        using var totals = Command(db, tx, """
            SELECT (SELECT coalesce(sum(size),0) FROM nodes) + coalesce(sum(size),0),
                   coalesce(sum(size-offset),0), count(*)
            FROM uploads
            """);
        using var reader = totals.ExecuteReader();
        reader.Read();
        if (size > store.QuotaBytes - reader.GetInt64(0)) throw new ApiError(507, "Storage quota exceeded.");
        if (instant) return;
        if (reader.GetInt64(2) >= 128) throw new ApiError(429, "Too many pending uploads.");

        // The longest matching mount also works when storage lives on a separate Linux volume.
        var root = Path.GetFullPath(store.Root) + Path.DirectorySeparatorChar;
        var volume = DriveInfo.GetDrives().Where(v => root.StartsWith(v.Name,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            .MaxBy(v => v.Name.Length) ?? new DriveInfo(Path.GetPathRoot(root)!);
        if (size > volume.AvailableFreeSpace - store.ReserveBytes - reader.GetInt64(1))
            throw new ApiError(507, "Insufficient free disk space.");
    }

    private UploadedFile AddNode(SqliteConnection db, SqliteTransaction tx, UploadSession upload,
        string hash, bool instant)
    {
        var id = Guid.NewGuid().ToString("N");
        long now = Now;
        using var insert = Command(db, tx, """
            INSERT INTO nodes (id,user_id,parent_id,name,is_dir,size,hash,created,updated)
            VALUES ($id,$u,$p,$n,0,$s,$h,$t,$t)
            """, ("$id", id), ("$u", userId), ("$p", upload.ParentId), ("$n", upload.Name),
            ("$s", upload.Size), ("$h", hash), ("$t", now));
        insert.ExecuteNonQuery();
        return new(id, upload.ParentId, upload.Name, upload.Size, hash, now, now, Instant: instant);
    }

    public (UploadSession? Session, UploadedFile? File) Start(string name, string? parentId,
        long size, string? expected, bool single)
    {
        if (size < 0) throw new ApiError(400, "Size cannot be negative.");
        var upload = new UploadSession(Guid.NewGuid().ToString("N"), parentId, Store.ValidName(name),
            size, Sha256(expected), 0, Now, false);

        using var db = store.Open();
        using var tx = db.BeginTransaction();
        CheckDestination(db, tx, upload);
        if (!single && upload.Hash != null)
        {
            // Do not let knowledge of a digest reveal or grant access to another user's files.
            using var own = Command(db, tx, """
                SELECT 1 FROM nodes WHERE user_id=$u AND hash=$h AND size=$s AND deleted IS NULL LIMIT 1
                """, ("$u", userId), ("$h", upload.Hash), ("$s", size));
            if (own.ExecuteScalar() != null && new FileInfo(store.BlobPath(upload.Hash)) is { Exists: true } blob
                && blob.Length == size)
            {
                CheckQuota(db, tx, size, true);
                var file = AddNode(db, tx, upload, upload.Hash, true);
                tx.Commit();
                return (null, file);
            }
        }

        CheckQuota(db, tx, size, false);
        using var insert = Command(db, tx, """
            INSERT INTO uploads (id,user_id,parent_id,name,size,hash,offset,updated,mode)
            VALUES ($id,$u,$p,$n,$s,$h,0,$t,$m)
            """, ("$id", upload.Id), ("$u", userId), ("$p", parentId), ("$n", upload.Name),
            ("$s", size), ("$h", upload.Hash), ("$t", upload.Updated), ("$m", single ? "single" : "chunk"));
        insert.ExecuteNonQuery();
        using (new FileStream(store.TempPath(upload.Id), FileMode.CreateNew, FileAccess.Write)) { }
        tx.Commit();
        return (upload, null);
    }

    private const string Query = """
        SELECT id,parent_id,name,size,hash,offset,updated,paused FROM uploads WHERE user_id=$u
        """;

    private static UploadSession Read(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
            reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetInt64(5), reader.GetInt64(6), reader.GetBoolean(7));

    public List<UploadSession> List()
    {
        using var db = store.Open();
        using var cmd = db.Cmd(Query + " AND mode='chunk' ORDER BY updated DESC", ("$u", userId));
        using var reader = cmd.ExecuteReader();
        List<UploadSession> sessions = [];
        while (reader.Read()) sessions.Add(Read(reader));
        return sessions;
    }

    public UploadSession Get(string id, bool writable = false)
    {
        using var db = store.Open();
        return Get(db, null, id, writable, false);
    }

    private UploadSession Get(SqliteConnection db, SqliteTransaction? tx, string id, bool writable, bool single)
    {
        using var cmd = Command(db, tx, Query + " AND id=$id AND mode=$m", ("$u", userId),
            ("$id", id), ("$m", single ? "single" : "chunk"));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new ApiError(404, "Upload not found.");
        var session = Read(reader);
        if (writable && session.Paused) throw new ApiError(409, "Upload is paused.");
        return session;
    }

    public UploadSession Advance(UploadSession upload, long offset)
    {
        using var db = store.Open();
        long now = Now;
        using var cmd = db.Cmd("""
            UPDATE uploads SET offset=$next, updated=$t
            WHERE id=$id AND user_id=$u AND offset=$prev AND paused=0
            """, ("$next", offset), ("$t", now), ("$id", upload.Id), ("$u", userId), ("$prev", upload.Offset));
        if (cmd.ExecuteNonQuery() != 1) throw new ApiError(409, "Upload was changed. Refresh its offset.");
        return upload with { Offset = offset, Updated = now };
    }

    public bool Pause(string id, bool pause)
    {
        using var db = store.Open();
        using var cmd = db.Cmd("""
            UPDATE uploads SET paused=$pause, updated=$t WHERE user_id=$u AND id=$id AND mode='chunk'
            """, ("$pause", pause), ("$t", Now), ("$u", userId), ("$id", id));
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool Remove(string id, bool single)
    {
        using var db = store.Open();
        using var tx = db.BeginTransaction();
        using var cmd = Command(db, tx, """
            DELETE FROM uploads WHERE user_id=$u AND id=$id AND mode=$m
            """, ("$u", userId), ("$id", id), ("$m", single ? "single" : "chunk"));
        if (cmd.ExecuteNonQuery() == 0) return false;
        // An active writer can keep its open handle until it observes the cancellation.
        File.Delete(store.TempPath(id));
        tx.Commit();
        return true;
    }

    public UploadedFile Promote(string id, string hash, bool single)
    {
        using var db = store.Open();
        using var tx = db.BeginTransaction();
        var session = Get(db, tx, id, true, single);
        if (session.Hash != null && session.Hash != hash) throw new ApiError(422, "SHA-256 mismatch.");
        string path = store.TempPath(id);
        if ((!single && session.Offset != session.Size) || new FileInfo(path).Length != session.Size)
            throw new ApiError(409, "Upload is incomplete.");
        CheckDestination(db, tx, session);
        var file = AddNode(db, tx, session, hash, false);
        using var remove = Command(db, tx, "DELETE FROM uploads WHERE id=$id AND user_id=$u",
            ("$id", id), ("$u", userId));
        remove.ExecuteNonQuery();
        File.Move(path, store.BlobPath(hash), true);
        tx.Commit();
        return file;
    }
}
