using System.Security.Cryptography;

namespace EasyNetdisk.Core;

public sealed partial class TransferEngine
{
    private const int ChunkSize = 1024 * 1024;
    private const FileOptions Sequential = FileOptions.Asynchronous | FileOptions.SequentialScan;

    private async Task Upload(Job job, CancellationToken ct)
    {
        Set(job, job.Item with { State = TransferState.Hashing, Error = null, BytesPerSecond = 0 });
        await using var source = new FileStream(job.Item.LocalPath, FileMode.Open, FileAccess.Read,
            FileShare.Read, 64 * 1024, Sequential);
        if (source.Length != job.Item.Size) throw new DiskException("本地文件大小已改变，请取消旧任务并重新上传。", 409);
        string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(source, ct));
        if (job.Item.Hash != null && job.Item.Hash != hash)
            throw new DiskException("本地文件内容已改变，请取消旧任务并重新上传。", 409);
        Set(job, job.Item with { Hash = hash }, save: true);

        UploadResult? session = null;
        if (job.Item.UploadId is string previous)
        {
            try
            {
                session = await _client.UploadInfo(previous, ct);
                if (session.Paused) await ResumeRemote(previous, ct);
            }
            catch (DiskException e) when (e.StatusCode == 404)
            {
                // A completed upload whose HTTP response was lost no longer has a session.
                if (await ResolveCommitted(job, ct)) return;
                Set(job, job.Item with { UploadId = null, Offset = 0 }, save: true);
            }
        }
        if (session == null)
        {
            ct.ThrowIfCancellationRequested();
            // Do not lose the new session ID when Pause races with the reservation response.
            using var reservation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            session = await _client.StartUpload(job.Item, reservation.Token);
            if (session.Instant)
            {
                AcceptUpload(job, session);
                return;
            }
            Set(job, job.Item with { UploadId = session.Id, Offset = session.Offset }, save: true);
        }

        if (session.Hash != hash || session.Size != source.Length || session.Name != job.Item.Name ||
            session.ParentId != job.Item.ParentId)
            throw new DiskException("服务器的上传会话与本地文件不符。", 409);
        var offset = session.Offset;
        source.Position = offset;
        Set(job, job.Item with { State = TransferState.Running, Offset = offset });
        byte[] buffer = new byte[ChunkSize];
        while (offset < source.Length)
        {
            int size = (int)Math.Min(source.Length - offset, buffer.Length);
            await source.ReadExactlyAsync(buffer.AsMemory(0, size), ct);
            var next = await _client.Append(session.Id, offset, buffer, size, ct);
            if (next.Id != session.Id || next.Offset != offset + size)
                throw new DiskException("上传偏移不一致，已停止写入，请重试。", 409);
            offset = next.Offset;
            Report(job, offset);
        }

        Set(job, job.Item with { State = TransferState.Verifying, Offset = offset, BytesPerSecond = 0 });
        var result = await _client.CompleteUpload(session.Id, ct);
        AcceptUpload(job, result);
    }

    private static void AcceptUpload(Job job, UploadResult result)
    {
        if (result.Hash != job.Item.Hash || job.Item.Size != result.Size || job.Item.Name != result.Name ||
            job.Item.ParentId != result.ParentId)
            throw new DiskException("服务器返回的文件信息或校验值不匹配。", 422);
        job.Item = job.Item with
        {
            State = TransferState.Completed, Offset = result.Size, Instant = result.Instant,
            FileId = result.Id, UploadId = null
        };
    }

    private async Task<bool> ResolveCommitted(Job job, CancellationToken ct)
    {
        int cursor = 0;
        while (true)
        {
            var page = await _client.ListAsync(job.Item.ParentId, job.Item.Name, cursor, 100, ct);
            var match = page.Items.FirstOrDefault(x => x.ParentId == job.Item.ParentId &&
                !x.IsDir && x.Name == job.Item.Name && x.Size == job.Item.Size && x.Hash == job.Item.Hash);
            if (match != null)
            {
                job.Item = job.Item with
                {
                    State = TransferState.Completed, Offset = match.Size, FileId = match.Id, UploadId = null
                };
                return true;
            }
            cursor += page.Items.Count;
            if (cursor >= page.Total || page.Items.Count == 0) return false;
        }
    }

    private async Task ResumeRemote(string id, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                await _client.Control(id, "resume", ct);
                return;
            }
            catch (DiskException ex) when (ex.StatusCode == 409 && i < 4)
            {
                await Task.Delay(250, ct);
            }
        }
    }

    private static string PartPath(TransferTask item) =>
        Path.Combine(Path.GetDirectoryName(item.LocalPath)!, ".easynetdisk-" + item.Id + ".part");

    private async Task Download(Job job, CancellationToken ct)
    {
        var file = await _client.GetAsync(job.Item.FileId!, ct);
        if (file.IsDir || file.Hash != job.Item.Hash || file.Size != job.Item.Size)
            throw new DiskException("下载源文件已改变，请重新选择文件。", 412);

        var part = PartPath(job.Item);
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        if (File.Exists(part))
        {
            if (File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))
                throw new DiskException("临时文件指向其他路径，请检查下载目录。", 409);
            await ResumeRemote(job.Item.Id, ct);
        }

        await using (var output = new FileStream(part, FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 64 * 1024, Sequential))
        {
            if (output.Length > file.Size) output.SetLength(0);
            output.Position = output.Length;
            Set(job, job.Item with
            {
                State = TransferState.Running, Error = null, BytesPerSecond = 0, Offset = output.Position
            });
            while (output.Position < file.Size)
                await _client.FetchPart(job.Item, output, n => Report(job, n), ct);

            Set(job, job.Item with { State = TransferState.Verifying, Offset = output.Position, BytesPerSecond = 0 });
            output.Position = 0;
            var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(output, ct));
            if (digest != file.Hash)
            {
                output.SetLength(0);
                Set(job, job.Item with { Offset = 0 });
                throw new DiskException("下载校验失败，已保留原文件，请从头重试。", 422);
            }
        }

        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            // A different app may have claimed this name while the transfer was running.
            var path = AvailablePath(job.Item.LocalPath, job.Item.Id);
            File.Move(part, path, overwrite: false);
            job.Item = job.Item with { LocalPath = path, State = TransferState.Completed, Offset = file.Size };
        }
    }
}
