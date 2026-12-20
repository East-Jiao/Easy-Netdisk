using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using System.Security.Claims;
using System.Text;

namespace EasyNetdisk.Server;

[ApiController, Authorize]
public abstract class ApiController : ControllerBase
{
    protected string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new ApiError(401, "请登录");
}

public sealed class ApiError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public static class Sql
{
    public static SqliteCommand Cmd(this SqliteConnection db, string sql, params (string, object?)[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (key, value) in args)
            cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }
}

// One private data root, outside any directory served by the web server.
public sealed class Store
{
    private readonly string _connection;
    public string Root { get; }
    public long QuotaBytes { get; }
    public long ReserveBytes { get; }

    public Store(IConfiguration config)
    {
        Root = Path.GetFullPath(config["Disk:Root"] ?? Path.Combine(AppContext.BaseDirectory, "data"));
        QuotaBytes = config.GetValue("Disk:QuotaBytes", 30L << 30);
        ReserveBytes = config.GetValue("Disk:ReserveBytes", 5L << 30);
        if (QuotaBytes <= 0 || ReserveBytes < 0)
            throw new InvalidOperationException("Check Disk quota and reserve.");
        Directory.CreateDirectory(Path.Combine(Root, "blobs"));
        Directory.CreateDirectory(Path.Combine(Root, "tmp"));
        _connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(Root, "disk.db"), ForeignKeys = true, DefaultTimeout = 5
        }.ToString();
        using var db = Open();
        using var init = db.Cmd(Schema);
        init.ExecuteNonQuery();
    }

    public SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }

    public string BlobPath(string hash) => Path.Combine(Root, "blobs", SafeKey(hash));
    public string TempPath(string id) => Path.Combine(Root, "tmp", SafeKey(id));

    private static string SafeKey(string key) =>
        key.Length is > 0 and <= 128 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? key : throw new ApiError(400, "存储标识无效");

    public static string ValidName(string? name)
    {
        name = name?.Trim().Normalize();
        if (string.IsNullOrEmpty(name) || name.EndsWith('.') || Encoding.UTF8.GetByteCount(name) > 255 ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
            throw new ApiError(400, "文件名为空、过长或包含非法字符");
        return name;
    }

    private const string Schema = """
        PRAGMA journal_mode=WAL;
        CREATE TABLE IF NOT EXISTS users(
            id TEXT PRIMARY KEY, name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            password TEXT NOT NULL, created INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS tokens(
            hash TEXT PRIMARY KEY, user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
            created INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS token_owner ON tokens(user_id,created);
        CREATE TABLE IF NOT EXISTS nodes(
            id TEXT PRIMARY KEY, user_id TEXT NOT NULL REFERENCES users(id), parent_id TEXT,
            name TEXT NOT NULL COLLATE NOCASE, is_dir INTEGER NOT NULL, size INTEGER NOT NULL CHECK(size>=0),
            hash TEXT, created INTEGER NOT NULL, updated INTEGER NOT NULL, deleted INTEGER, trash_id TEXT);
        CREATE UNIQUE INDEX IF NOT EXISTS live_name ON nodes(user_id,ifnull(parent_id,''),name)
            WHERE deleted IS NULL;
        CREATE INDEX IF NOT EXISTS directory ON nodes(user_id,parent_id);
        CREATE INDEX IF NOT EXISTS recycle ON nodes(user_id,trash_id);
        CREATE INDEX IF NOT EXISTS content ON nodes(hash,user_id);
        CREATE TABLE IF NOT EXISTS uploads(
            id TEXT PRIMARY KEY, user_id TEXT NOT NULL REFERENCES users(id), parent_id TEXT,
            name TEXT NOT NULL, size INTEGER NOT NULL CHECK(size>=0), hash TEXT,
            offset INTEGER NOT NULL, updated INTEGER NOT NULL, paused INTEGER NOT NULL DEFAULT 0,
            mode TEXT NOT NULL DEFAULT 'chunk');
        CREATE INDEX IF NOT EXISTS pending ON uploads(user_id,updated);
        """;
}
