using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;

namespace EasyNetdisk.Server;

public record SessionInfo(string UserId, string Username, string Token);

public sealed class AccountService(Store store, IPasswordHasher<string> hasher)
{
    // Unknown users follow the same password verification path as existing users.
    private readonly string dummyHash = hasher.HashPassword("", DiskIdentity.GenerateToken());

    public SessionInfo Register(string? username, string? password)
    {
        var name = ValidateUsername(username);
        var id = Guid.NewGuid().ToString("N");
        var digest = hasher.HashPassword(id, ValidatePassword(password));

        using var db = store.Open();
        using var tx = db.BeginTransaction();
        using var insert = db.Cmd("""
            INSERT INTO users(id, name, password, created)
            VALUES ($id, $name, $password, $now) ON CONFLICT(name) DO NOTHING
            """, ("$id", id), ("$name", name), ("$password", digest), ("$now", Now()));
        insert.Transaction = tx;
        if (insert.ExecuteNonQuery() == 0)
            throw new ApiError(409, "用户名已占用");
        var session = IssueToken(tx, id, name);
        tx.Commit();
        return session;
    }

    public SessionInfo Login(string? username, string? password)
    {
        var name = ValidateUsername(username);
        var secret = ValidatePassword(password);
        using var db = store.Open();
        using var find = db.Cmd("SELECT id, name, password FROM users WHERE name = $name", ("$name", name));
        string? id = null;
        var digest = dummyHash;
        using (var reader = find.ExecuteReader())
        {
            if (reader.Read())
            {
                id = reader.GetString(0);
                name = reader.GetString(1);
                digest = reader.GetString(2);
            }
        }

        var result = hasher.VerifyHashedPassword(id ?? "", digest, secret);
        if (id == null || result == PasswordVerificationResult.Failed)
            throw new ApiError(401, "用户名或密码错误");

        var replacement = result == PasswordVerificationResult.SuccessRehashNeeded
            ? hasher.HashPassword(id, secret) : digest;
        // Do expensive work before acquiring the write lock, then check for a concurrent reset.
        using var tx = db.BeginTransaction();
        using var check = db.Cmd("""
            UPDATE users SET password = $new WHERE id = $id AND password = $old
            """, ("$id", id), ("$old", digest), ("$new", replacement));
        check.Transaction = tx;
        if (check.ExecuteNonQuery() == 0)
            throw new ApiError(401, "用户名或密码错误");
        var session = IssueToken(tx, id, name);
        tx.Commit();
        return session;
    }

    public void Logout(string id, string? tokenHash)
    {
        using var db = store.Open();
        using var tx = db.BeginTransaction();
        Revoke(tx, id, tokenHash);
        tx.Commit();
    }

    public void ChangePassword(string id, string? currentPassword, string? newPassword)
    {
        var current = ValidatePassword(currentPassword);
        var next = ValidatePassword(newPassword);
        if (current == next)
            throw new ApiError(400, "新密码须与当前密码不同");

        using var db = store.Open();
        using var read = db.Cmd("SELECT password FROM users WHERE id = $id", ("$id", id));
        var oldHash = read.ExecuteScalar() as string;
        if (oldHash == null ||
            hasher.VerifyHashedPassword(id, oldHash, current) == PasswordVerificationResult.Failed)
            throw new ApiError(403, "当前密码错误");

        var newHash = hasher.HashPassword(id, next);
        using var tx = db.BeginTransaction();
        using var update = db.Cmd("""
            UPDATE users SET password = $new WHERE id = $id AND password = $old
            """, ("$new", newHash), ("$id", id), ("$old", oldHash));
        update.Transaction = tx;
        if (update.ExecuteNonQuery() == 0)
            throw new ApiError(409, "凭据已更新，请重新登录");
        Revoke(tx, id, null);
        tx.Commit();
    }

    private static void Revoke(SqliteTransaction tx, string id, string? tokenHash)
    {
        using var delete = tx.Connection!.Cmd("""
            DELETE FROM tokens WHERE user_id = $id AND ($hash IS NULL OR hash = $hash)
            """, ("$id", id), ("$hash", tokenHash));
        delete.Transaction = tx;
        delete.ExecuteNonQuery();
    }

    private static SessionInfo IssueToken(SqliteTransaction tx, string id, string name)
    {
        var raw = DiskIdentity.GenerateToken();
        var db = tx.Connection ?? throw new InvalidOperationException("Session transaction is closed");
        using var insert = db.Cmd("""
            INSERT INTO tokens(hash, user_id, created) VALUES ($hash, $id, $now)
            """, ("$hash", DiskIdentity.Digest(raw)), ("$id", id), ("$now", Now()));
        insert.Transaction = tx;
        insert.ExecuteNonQuery();
        using var trim = db.Cmd("""
            DELETE FROM tokens WHERE hash IN (
                SELECT hash FROM tokens WHERE user_id = $id ORDER BY rowid DESC LIMIT -1 OFFSET 20
            )
            """, ("$id", id));
        trim.Transaction = tx;
        trim.ExecuteNonQuery();
        return new SessionInfo(id, name, raw);
    }

    private static string ValidateUsername(string? username)
    {
        var name = username?.Trim() ?? "";
        if (!Regex.IsMatch(name, @"\A[a-zA-Z0-9._\-\u4e00-\u9fff]{3,64}\z"))
            throw new ApiError(400, "用户名须为 3 到 64 位中英文、数字、点、下划线或短横线");
        return name;
    }

    private static string ValidatePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 12 or > 256)
            throw new ApiError(400, "密码长度须为 12 到 256 个字符且不能全为空白");
        return password;
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
