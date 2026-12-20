using Microsoft.Data.Sqlite;

namespace EasyNetdisk.Server;

/// <summary>Recover reservations after a restart and reclaim only unreferenced managed files.</summary>
public sealed class StorageCleanup(Store store, TransferQueue queue, IConfiguration config,
    ILogger<StorageCleanup> log) : BackgroundService
{
    private FileStream? _instance;
    private const string Retired = ".retired";
    private string Temp => Path.Combine(store.Root, "tmp");
    private string Blobs => Path.Combine(store.Root, "blobs");

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // A second process cannot distinguish abandoned single requests from live ones.
        // Acquire before Kestrel starts accepting requests, and retain for the host's lifetime.
        _instance = new FileStream(Path.Combine(store.Root, ".instance.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var db = store.Open();
        using var users = db.Cmd("SELECT 1 FROM users LIMIT 1");
        if (users.ExecuteScalar() == null && Directory.EnumerateFiles(Blobs)
            .Any(path => Managed(Path.GetFileName(path), 64)))
            throw new InvalidOperationException("Blobs exist without accounts. Check the database before starting.");

        // Single-request uploads cannot resume. Their temp files are collected in the first pass.
        using var remove = db.Cmd("DELETE FROM uploads WHERE mode='single'");
        remove.ExecuteNonQuery();
        return base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        base.Dispose();
        _instance?.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int seconds = Math.Clamp(config.GetValue("Disk:CleanupSeconds", 900), 1, 86400);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var db = store.Open();
                Expire(db, stoppingToken);
                Sweep(db, Temp, 32, "SELECT 1 FROM uploads WHERE id=$key LIMIT 1", stoppingToken);
                // Recycle-bin entries and shared references owned by any user must count too.
                Sweep(db, Blobs, 64, "SELECT 1 FROM nodes WHERE hash=$key LIMIT 1", stoppingToken);
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                log.LogWarning(ex, "Storage maintenance will retry on the next pass.");
            }
            await Task.Delay(TimeSpan.FromSeconds(seconds), stoppingToken);
        }
    }

    private void Expire(SqliteConnection db, CancellationToken token)
    {
        long cutoff = DateTimeOffset.UtcNow.AddHours(-24).ToUnixTimeMilliseconds();
        using var find = db.Cmd("SELECT user_id,id FROM uploads WHERE mode='chunk' AND updated<$t", ("$t", cutoff));
        List<(string User, string Id)> candidates = [];
        using (var reader = find.ExecuteReader())
            while (reader.Read()) candidates.Add((reader.GetString(0), reader.GetString(1)));

        foreach (var (user, id) in candidates)
        {
            token.ThrowIfCancellationRequested();
            using var tx = db.BeginTransaction();
            using var remove = db.Cmd("""
                DELETE FROM uploads WHERE user_id=$u AND id=$id AND mode='chunk' AND updated<$t
                """, ("$u", user), ("$id", id), ("$t", cutoff));
            remove.Transaction = tx;
            // An idle session can become active between the scan and the delete. Hold the
            // queue gate for this single DB action so lease acquisition sees committed state.
            queue.WhenIdle(user, id, () =>
            {
                remove.ExecuteNonQuery();
                tx.Commit();
            });
        }
    }

    private static bool Managed(string key, int digits) =>
        key.Length == digits && key.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private void Sweep(SqliteConnection db, string directory, int digits, string query, CancellationToken token)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return;
        using var lookup = db.Cmd(query, ("$key", ""));
        foreach (string path in Directory.EnumerateFiles(directory))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            bool pending = name.EndsWith(Retired, StringComparison.Ordinal);
            string key = pending ? name[..^Retired.Length] : name;
            if (!Managed(key, digits)) continue;

            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                lookup.Parameters[0].Value = key;
                if (lookup.ExecuteScalar() != null) continue;

                // No write lock during directory scans or slow deletion of a large file.
                // The final lookup and rename serialize with uploads and catalog mutations.
                string retired = pending ? path : path + Retired;
                if (!pending)
                {
                    using var tx = db.BeginTransaction();
                    using var check = db.Cmd(query, ("$key", key));
                    check.Transaction = tx;
                    if (check.ExecuteScalar() != null) continue;
                    File.Move(path, retired);
                    tx.Commit();
                }
                File.Delete(retired);
            }
            catch (FileNotFoundException) { /* Already moved or removed by a concurrent request. */ }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(ex, "A storage item could not be reclaimed. It will be checked again.");
            }
        }
    }
}
