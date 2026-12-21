using EasyNetdisk.Core;
using System.Security.Cryptography;

// Intentionally creates and empties a throwaway account. Never point this at production.
if (args.Length != 1 || !Uri.TryCreate(args[0], UriKind.Absolute, out var url) || !url.IsLoopback)
    throw new ArgumentException("Pass the URL of a disposable loopback Easy-Netdisk instance.");
var run = Guid.NewGuid().ToString("N");
var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, run));
try
{
    using var api = new DiskClient(args[0]);
    string username = "test" + run;
    string password = Guid.NewGuid().ToString();
    var auth = await api.RegisterAsync(username, password, Environment.GetEnvironmentVariable("Identity__InviteCode"));
    Check((await api.MeAsync()).UserId == auth.UserId, "account");
    await api.LogoutAsync();
    auth = await api.LoginAsync(username, password);
    using var restored = new DiskClient(args[0] + "/api", auth.Token);
    Check((await restored.MeAsync()).Username == username, "token restoration");
    var folder = await api.CreateFolderAsync("资料 #&% 中文");
    var sub = await api.CreateFolderAsync("子目录", folder.Id);
    await api.RenameAsync(sub.Id, "移动测试");
    Check((await api.ListAsync(folder.Id, "移动")).Items.Single().Name == "移动测试", "search");
    var clone = (await api.BatchAsync("copy", [sub.Id])).Single();
    await api.DeleteAsync(clone);
    Check((await api.TrashAsync()).Items.Single().Id == clone, "recycle");
    await api.RestoreAsync(clone);
    await api.BatchAsync("delete", [clone]);
    await api.PurgeAsync(clone);
    Console.WriteLine("PASS authentication, token reuse, catalog, batch, trash and search");

    string source = Path.Combine(root.FullName, "上传.bin");
    byte[] content = RandomNumberGenerator.GetBytes(10 * 1024 * 1024 + 713);
    await File.WriteAllBytesAsync(source, content);
    string sha = Convert.ToHexStringLower(SHA256.HashData(content));
    string uploadId;
    string downloadId;
    string state = Path.Combine(root.FullName, "state");
    await using (var engine = new TransferEngine(api, auth.UserId, state, 1))
    {
        PauseOnce(engine, upload: true);
        uploadId = await engine.UploadAsync(source, folder.Id);
        var paused = await Wait(engine, uploadId, TransferState.Paused);
        Check(paused.Offset > 0 && paused.Offset < paused.Size && paused.UploadId != null, "upload pause");
    }
    string snapshot = File.ReadAllText(Directory.GetFiles(state, "*.json").Single());
    Check(!snapshot.Contains(auth.Token) && !snapshot.Contains(password), "no persisted credentials");
    await using (var isolated = new TransferEngine(restored, "another-account", state))
        Check(isolated.Tasks.Count == 0, "account isolation");

    await using (var engine = new TransferEngine(restored, auth.UserId, state, 1))
    {
        Check(engine.Tasks.Single().State == TransferState.Paused, "upload recovery");
        await engine.ResumeAsync(uploadId);
        var done = await Wait(engine, uploadId, TransferState.Completed);
        var remote = await api.GetAsync(done.FileId!);
        Check(remote.Hash == sha && await api.VerifyAsync(remote.Id), "verified upload");
        var second = await engine.UploadAsync(source, folder.Id, "第二份.bin");
        Check((await Wait(engine, second, TransferState.Completed)).Instant, "same-user fast copy");
        var empty = Path.Combine(root.FullName, "empty");
        await File.WriteAllBytesAsync(empty, []);
        var zero = await Wait(engine, await engine.UploadAsync(empty), TransferState.Completed);
        var emptyPath = Path.Combine(root.FullName, "empty-copy");
        await Wait(engine, await engine.DownloadAsync(await api.GetAsync(zero.FileId!), emptyPath), TransferState.Completed);
        Check(new FileInfo(emptyPath).Length == 0, "empty file");

        var image = Path.Combine(root.FullName, "pixel.png");
        var pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9Z2FIAAAAASUVORK5CYII=");
        await File.WriteAllBytesAsync(image, pixel);
        var uploaded = await Wait(engine, await engine.UploadAsync(image), TransferState.Completed);
        Check((await api.PreviewAsync(uploaded.FileId!)).SequenceEqual(pixel), "image preview");

        var collision = await engine.UploadAsync(source, folder.Id);
        await Wait(engine, collision, TransferState.Failed);
        await api.RenameAsync(remote.Id, "已重命名.bin");
        await engine.RetryAsync(collision);
        await Wait(engine, collision, TransferState.Completed);
        PauseOnce(engine, upload: false);
        downloadId = await engine.DownloadAsync(remote, source);
        var cancel = await engine.DownloadAsync(remote, Path.Combine(root.FullName, "canceled"));
        await engine.CancelAsync(cancel);
        Check((await Wait(engine, cancel, TransferState.Canceled)).Offset == 0, "queued cancellation");
        var part = await Wait(engine, downloadId, TransferState.Paused);
        Check(part.Offset > 0 && part.Offset < part.Size, "download pause");
        Console.WriteLine("PASS upload restart, SHA-256, instant transfer, retry, empty files, preview, queue and pause");
    }

    await using (var engine = new TransferEngine(restored, auth.UserId, state))
    {
        await engine.ResumeAllAsync();
        var complete = await Wait(engine, downloadId, TransferState.Completed);
        Check(complete.LocalPath != source, "conflicting download name");
        Check((await File.ReadAllBytesAsync(complete.LocalPath)).SequenceEqual(content), "download bytes");
        Check((await File.ReadAllBytesAsync(source)).SequenceEqual(content), "original not overwritten");
        Check((await api.StorageAsync()).UsedBytes > 2 * content.Length, "usage");
        await engine.ClearFinishedAsync();
        Check(engine.Tasks.Count == 0, "clear completed");
    }

    await api.DeleteAsync(folder.Id);
    await api.EmptyTrashAsync();
    await api.ChangePasswordAsync(password, password + "!");
    try { await restored.MeAsync(); throw new Exception("revocation failed"); }
    catch (DiskException ex) when (ex.StatusCode == 401) { }
    await api.LoginAsync(username, password + "!");
    await api.LogoutAsync(all: true);
    Console.WriteLine("PASS resumed range download, collision handling, storage, password and revocation");
}
finally
{
    if (root.Parent?.FullName == new DirectoryInfo(AppContext.BaseDirectory).FullName.TrimEnd(Path.DirectorySeparatorChar)
        && root.Name == run)
        root.Delete(recursive: true);
}

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("Failed: " + label);
}

static void PauseOnce(TransferEngine engine, bool upload)
{
    int fired = 0;
    engine.Changed += () =>
    {
        var item = engine.Tasks.FirstOrDefault(x => x.IsUpload == upload && x.State == TransferState.Running &&
            x.Offset > 0 && x.Offset < x.Size);
        if (item != null && Interlocked.Exchange(ref fired, 1) == 0) _ = engine.PauseAsync(item.Id);
    };
}

static async Task<TransferTask> Wait(TransferEngine engine, string id, TransferState goal)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (true)
    {
        var current = engine.Tasks.Single(j => j.Id == id);
        if (current.State == goal) return current;
        if (current.State is TransferState.Failed or TransferState.Canceled or TransferState.Completed)
            throw new InvalidOperationException($"{current.Name} expected {goal}, got {current.State}: {current.Error}");
        await Task.Delay(20, deadline.Token);
    }
}
