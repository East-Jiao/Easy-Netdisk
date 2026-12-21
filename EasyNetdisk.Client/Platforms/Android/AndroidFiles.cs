using Android.Content;
using Android.OS;
using Android.Provider;
using AndroidUri = Android.Net.Uri;
using AppContext = Android.App.Application;

namespace EasyNetdisk.Client;

/// <summary>Only local files leave this adapter. The UI decides when and where to upload them.</summary>
public static partial class AndroidFiles
{
    private const int MaxBatch = 100;
    private const long ReserveBytes = 128L << 20;
    private static readonly SemaphoreSlim CopyGate = new(1, 1);
    private static readonly List<string> Pending = [];
    private static int importing;

    public static event Action? SharesReady;
    public static event Action<string>? ShareFailed;

    public static IReadOnlyList<string> TakeShares()
    {
        lock (Pending)
        {
            var paths = Pending.ToArray();
            Pending.Clear();
            return paths;
        }
    }

    private static ContentResolver Resolver => AppContext.Context.ContentResolver
        ?? throw new IOException("系统文件服务不可用");

    internal static void Receive(Intent? intent)
    {
        if (intent?.Action is not (Intent.ActionSend or Intent.ActionSendMultiple) ||
            intent.Flags.HasFlag(ActivityFlags.LaunchedFromHistory)) return;
        try
        {
            // Some system file managers set only ClipData. Others populate only EXTRA_STREAM.
            var sources = ReadUris(intent).DistinctBy(u => u.ToString()).Take(MaxBatch + 1).ToList();
            if (sources.Count == 0) { Report("请选择文件或图片进行分享"); return; }
            lock (Pending)
            {
                if (sources.Count + importing + Pending.Count > MaxBatch)
                {
                    Report("同时最多接收 100 个文件，请分批分享");
                    return;
                }
                importing += sources.Count;
            }
            _ = Task.Run(() => ImportAsync(sources));
        }
        catch (Exception)
        {
            // Intent extras originate in another app and can be malformed.
            Report("无法读取系统分享内容，请重新选择文件");
        }
    }

    private static IEnumerable<AndroidUri> ReadUris(Intent intent)
    {
        if (intent.ClipData is { } clip)
        {
            if (clip.ItemCount > MaxBatch) throw new InvalidDataException();
            for (var index = 0; index < clip.ItemCount; index++)
                if (clip.GetItemAt(index)?.Uri is { } uri) yield return uri;
        }
        var type = Java.Lang.Class.FromType(typeof(AndroidUri));
        if (intent.Action == Intent.ActionSendMultiple)
        {
            var items = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent.GetParcelableArrayListExtra(Intent.ExtraStream, type)
                : intent.GetParcelableArrayListExtra(Intent.ExtraStream);
            if (items is null) yield break;
            if (items.Count > MaxBatch) throw new InvalidDataException();
            foreach (var item in items)
                if (item is AndroidUri uri) yield return uri;
        }
        else
        {
            var item = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? intent.GetParcelableExtra(Intent.ExtraStream, type)
                : intent.GetParcelableExtra(Intent.ExtraStream);
            if (item is AndroidUri uri) yield return uri;
        }
    }

    private static async Task ImportAsync(List<AndroidUri> sources)
    {
        await CopyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var uri in sources)
            {
                try
                {
                    var path = await StageAsync(uri).ConfigureAwait(false);
                    lock (Pending) Pending.Add(path);
                    MainThread.BeginInvokeOnMainThread(() => SharesReady?.Invoke());
                }
                catch (Exception)
                {
                    Report("无法接收一个分享文件，请确认文件可访问且本机空间充足");
                }
                finally
                {
                    lock (Pending) importing--;
                }
            }
        }
        finally { CopyGate.Release(); }
    }

    private static async Task<string> StageAsync(AndroidUri uri)
    {
        // Reject file:// and self-references from explicit intents sent by other apps.
        var authority = uri.Authority?.Split('@')[^1];
        var own = AppContext.Context.PackageName;
        if (uri.Scheme != "content" || string.IsNullOrEmpty(authority) ||
            authority.Equals(own, StringComparison.OrdinalIgnoreCase) ||
            authority.StartsWith(own + ".", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();

        var resolver = Resolver;
        using var input = resolver.OpenInputStream(uri) ?? throw new IOException();
        var folder = Path.Combine(FileSystem.Current.CacheDirectory, "shared", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, DisplayName(resolver, uri));
        Directory.CreateDirectory(folder);
        try
        {
            // A temporary URI grant may end when the sending activity goes away.
            // Copy off the UI thread, keeping enough phone storage free for normal operation.
            using var stats = new StatFs(folder);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            byte[] buffer = new byte[65536];
            long untilCheck = 0;
            while (true)
            {
                if (untilCheck <= 0)
                {
                    stats.Restat(folder);
                    untilCheck = Math.Min(stats.AvailableBytes - ReserveBytes, 8L << 20);
                    if (untilCheck < buffer.Length) throw new IOException();
                }
                var read = await input.ReadAsync(buffer).ConfigureAwait(false);
                if (read == 0) return path;
                await output.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                untilCheck -= read;
            }
        }
        catch
        {
            File.Delete(path);
            Directory.Delete(folder);
            throw;
        }
    }

    private static string DisplayName(ContentResolver resolver, AndroidUri uri)
    {
        try
        {
            using var row = resolver.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (row?.MoveToFirst() == true && row.GetString(0) is { } name)
                return SafeName(name);
        }
        catch (Exception) { /* A readable document may not expose display metadata. */ }
        return $"共享文件-{Guid.NewGuid():N}";
    }

    private static string SafeName(string fileName)
    {
        var name = new string(fileName.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)
            ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (name.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(name) > 255)
            throw new InvalidDataException("文件名为空或过长");
        return name;
    }

    private static void Report(string message) => MainThread.BeginInvokeOnMainThread(() => ShareFailed?.Invoke(message));
}
