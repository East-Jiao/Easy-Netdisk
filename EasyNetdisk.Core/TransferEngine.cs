using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EasyNetdisk.Core;

/// <summary>
/// Local FIFO for one account. All UI-facing state is immutable. A job owns its slot until
/// the HTTP stream, local file and any pause/cancel operation have actually finished.
/// </summary>
public sealed partial class TransferEngine : IAsyncDisposable
{
    private sealed class Job(TransferTask item)
    {
        public TransferTask Item = item;
        public CancellationTokenSource? Stop;
        public Task? Worker;
        public TransferState? Request;
        public long Sample = Stopwatch.GetTimestamp();
        public long LastOffset;
    }

    private readonly object _gate = new();
    private readonly List<Job> _jobs = [];
    private readonly DiskClient _client;
    private readonly string _userId;
    private readonly int _concurrency;
    private readonly string _state;
    private bool _closed;

    public event Action? Changed;
    public IReadOnlyList<TransferTask> Tasks
    {
        get { lock (_gate) return _jobs.Select(j => j.Item).ToArray(); }
    }

    public TransferEngine(DiskClient client, string userId, string stateDirectory, int concurrency = 2)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        _userId = userId;
        _concurrency = Math.Clamp(concurrency, 1, 6);
        var scope = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(client.Origin + "\n" + userId)));
        _state = Path.Combine(Path.GetFullPath(stateDirectory), $"transfers-{scope}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_state)!);
        if (File.Exists(_state))
        {
            try
            {
                var records = JsonSerializer.Deserialize(File.ReadAllBytes(_state), WireJson.Default.TransferTaskArray);
                if (records == null) throw new JsonException();
                var ids = new HashSet<string>();
                foreach (var task in records)
                {
                    if (task == null || !Guid.TryParseExact(task.Id, "N", out _) || !ids.Add(task.Id) ||
                        string.IsNullOrWhiteSpace(task.Name) || !Path.IsPathFullyQualified(task.LocalPath) ||
                        task.Size < 0 || task.Offset < 0 || task.Offset > task.Size || !Enum.IsDefined(task.State))
                        throw new JsonException();
                    var state = IsPending(task.State) ? TransferState.Paused : task.State;
                    _jobs.Add(new Job(task with { State = state, BytesPerSecond = 0 }));
                }
            }
            catch (JsonException ex)
            {
                throw new DiskException("本地传输记录损坏，原记录已保留，请检查应用数据目录。", 0, ex);
            }
        }
        _client = client.PinSession();
    }

    // Only the transfer DTO is serialized. Authentication material belongs to the platform's secure store.
    private void Save()
    {
        try
        {
            byte[] state = JsonSerializer.SerializeToUtf8Bytes(_jobs.Select(x => x.Item).ToArray(),
                WireJson.Default.TransferTaskArray);
            File.WriteAllBytes(_state + ".new", state);
            File.Move(_state + ".new", _state, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DiskException("无法保存传输记录，请检查本地空间及目录权限。", 0, ex);
        }
    }

    private static bool IsPending(TransferState state) => state is TransferState.Queued or
        TransferState.Hashing or TransferState.Running or TransferState.Verifying;

    private void Notify()
    {
        // Observers such as a closed MAUI window must never break the worker's cleanup path.
        try { Changed?.Invoke(); }
        catch (Exception ex) { Debug.WriteLine($"Transfer observer error: {ex.GetType().Name}"); }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public Task<string> UploadAsync(string localPath, string? parentId = null, string? name = null)
    {
        var source = new FileInfo(localPath);
        if (!source.Exists) throw new DiskException("找不到上传文件，请重新选择。");
        string title = string.IsNullOrWhiteSpace(name) ? source.Name : name.Trim();
        return Enqueue(new(NewId(), title, source.FullName, true, source.Length, Now, parentId));
    }

    public Task<string> DownloadAsync(FileEntry file, string destinationPath)
    {
        if (file.IsDir || file.Size < 0 || !DiskClient.ValidHash(file.Hash))
            throw new DiskException("请选择有完整校验信息的文件。");
        string path = Path.GetFullPath(destinationPath);
        if (string.IsNullOrWhiteSpace(Path.GetFileName(path)))
            throw new DiskException("请选择下载文件的完整保存路径。");
        return Enqueue(new(NewId(), file.Name, path, false, file.Size, Now, file.ParentId, file.Id, file.Hash));
    }

    private string AvailablePath(string path, string id)
    {
        string candidate = path;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (int i = 1; File.Exists(candidate) || Directory.Exists(candidate) ||
            _jobs.Any(j => !j.Item.IsUpload && j.Item.Id != id &&
                j.Item.State is not (TransferState.Canceled or TransferState.Completed) &&
                j.Item.LocalPath.Equals(candidate, comparison)); i++)
        {
            candidate = Path.Combine(Path.GetDirectoryName(path)!,
                $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
        }
        return candidate;
    }

    private Task<string> Enqueue(TransferTask item)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!item.IsUpload) item = item with { LocalPath = AvailablePath(item.LocalPath, item.Id) };
            var job = new Job(item);
            _jobs.Add(job);
            try { Save(); }
            catch { _jobs.Remove(job); throw; }
            Schedule();
        }
        Notify();
        return Task.FromResult(item.Id);
    }

    private void Schedule()
    {
        if (_closed) return;
        var room = _concurrency - _jobs.Count(j => j.Worker != null);
        foreach (var job in _jobs.Where(j => j.Item.State == TransferState.Queued && j.Worker == null).Take(room))
        {
            job.Stop = new();
            job.Request = null;
            job.Worker = Task.Run(() => Run(job));
        }
    }

    private Job Find(string id) => _jobs.FirstOrDefault(x => x.Item.Id == id)
        ?? throw new DiskException("本地传输任务不存在。");

    public Task PauseAsync(string id) => StopAsync([id], TransferState.Paused);
    public Task CancelAsync(string id) => StopAsync([id], TransferState.Canceled);
    public Task PauseAllAsync() => StopAsync(null, TransferState.Paused);
    public Task ResumeAsync(string id) => Restart(id);
    public Task RetryAsync(string id) => Restart(id);
    public Task ResumeAllAsync() => Restart(null);

    private async Task StopAsync(string[]? ids, TransferState target)
    {
        var waiting = new List<Task>();
        lock (_gate)
        {
            foreach (var job in ids == null ? _jobs.ToArray() : ids.Select(Find).ToArray())
            {
                if (job.Item.State is TransferState.Completed or TransferState.Canceled) continue;
                if (target == TransferState.Paused && !IsPending(job.Item.State)) continue;
                if (job.Request != TransferState.Canceled) job.Request = target;
                if (job.Worker == null)
                {
                    if (target == TransferState.Paused)
                    {
                        job.Item = job.Item with { State = TransferState.Paused };
                        continue;
                    }
                    job.Worker = Task.Run(() => Finish(job, null));
                }
                job.Stop?.Cancel();
                waiting.Add(job.Worker);
            }
            Save();
        }
        Notify();
        await Task.WhenAll(waiting).ConfigureAwait(false);
    }

    private Task Restart(string? id)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            foreach (var job in id == null ? _jobs.ToArray() : [Find(id)])
            {
                if (job.Worker != null || job.Item.State is not (TransferState.Paused or TransferState.Failed)) continue;
                job.Request = null;
                job.Item = job.Item with { State = TransferState.Queued, Error = null };
            }
            Save();
            Schedule();
        }
        Notify();
        return Task.CompletedTask;
    }

    public Task ClearFinishedAsync()
    {
        lock (_gate)
        {
            _jobs.RemoveAll(j => j.Item.State is TransferState.Completed or TransferState.Canceled);
            Save();
        }
        Notify();
        return Task.CompletedTask;
    }

    private void Set(Job job, TransferTask updated, bool save = false)
    {
        lock (_gate)
        {
            job.Item = updated;
            job.Sample = Stopwatch.GetTimestamp();
            job.LastOffset = updated.Offset;
            if (save) Save();
        }
        Notify();
    }

    private void Report(Job job, long offset)
    {
        lock (_gate)
        {
            var elapsed = Stopwatch.GetElapsedTime(job.Sample).TotalSeconds;
            if (elapsed < 0.15 && job.Item.Offset != 0 && offset != job.Item.Size) return;
            var speed = elapsed > 0 ? Math.Max(0, offset - job.LastOffset) / elapsed : 0;
            job.Item = job.Item with { Offset = offset, BytesPerSecond = speed };
            job.Sample = Stopwatch.GetTimestamp();
            job.LastOffset = offset;
        }
        Notify();
    }

    private async Task Run(Job job)
    {
        var ct = job.Stop!.Token;
        Exception? error = null;
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var owner = await _client.MeAsync(ct);
                    if (owner.UserId != _userId) throw new DiskException("传输记录与当前账户不匹配。", 401);
                    if (job.Item.IsUpload) await Upload(job, ct);
                    else await Download(job, ct);
                    break;
                }
                catch (DiskException ex) when (attempt < 2 && ex.StatusCode is 0 or 408 or 429 or 502 or 503 or 504)
                {
                    Set(job, job.Item with { Error = $"网络请求失败，正在重试（{attempt + 1}/2）" });
                    await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
                }
            }
        }
        catch (Exception ex) { error = ex; }
        await Finish(job, error);
    }

    private async Task Finish(Job job, Exception? error)
    {
        TransferState? request;
        lock (_gate) request = job.Request;
        bool completed = job.Item.State == TransferState.Completed;
        string? warning = null;
        if (!completed && request != null)
        {
            bool cancel = request == TransferState.Canceled;
            var remote = job.Item.IsUpload ? job.Item.UploadId : job.Item.Id;
            if (remote != null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await _client.Control(remote, cancel ? "cancel" : "pause", timeout.Token); }
                catch (Exception) { warning = "本地已停止。远端任务未确认，未完成的分片会按服务器策略过期。"; }
            }
            if (cancel && !job.Item.IsUpload)
            {
                try { File.Delete(PartPath(job.Item)); }
                catch (Exception) { warning = "任务已取消，未能移除本地临时文件。"; }
            }
        }
        lock (_gate)
        {
            var final = completed ? TransferState.Completed : request ?? TransferState.Failed;
            job.Item = job.Item with
            {
                State = final, BytesPerSecond = 0,
                Error = final == TransferState.Failed ? Explain(error) : warning
            };
            job.Stop?.Dispose();
            job.Stop = null;
            job.Worker = null;
            job.Request = null;
            try { Save(); }
            catch (DiskException ex) { job.Item = job.Item with { Error = ex.Message }; }
            Schedule();
        }
        Notify();
    }

    private static string Explain(Exception? error) => error switch
    {
        DiskException e => e.Message,
        UnauthorizedAccessException => "无法访问本地文件，请检查目录权限。",
        FileNotFoundException => "本地文件已不存在，请重新选择。",
        IOException => "本地文件读写失败，请检查存储空间或文件占用情况。",
        OperationCanceledException => "网络请求超时，可重试。",
        _ => "传输未能完成，请稍后重试。"
    };

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
        }
        try { await PauseAllAsync().ConfigureAwait(false); }
        finally { _client.Dispose(); }
    }
}
