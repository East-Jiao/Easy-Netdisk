using System.Buffers;
using System.Security.Cryptography;

namespace EasyNetdisk.Server;

internal static class UploadStream
{
    private const int BufferSize = 64 * 1024;

    // Content-Length delimits this request. The durable session offset is changed only after
    // this method has flushed the entire request, including any optional per-part digest check.
    public static async Task<string> Append(Stream input, string path, long offset, long count,
        string? expectedHash, TransferQueue.Lease lease)
    {
        await using var output = new FileStream(path, FileMode.Open, FileAccess.Write,
            FileShare.Read | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (output.Length < offset) throw new ApiError(409, "Staged data is incomplete. Restart the upload.");
        output.SetLength(offset); // Drop a tail left by a process crash before the DB commit.
        output.Position = offset;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long next = offset;
            while (next < offset + count)
            {
                int wanted = (int)Math.Min(BufferSize, offset + count - next);
                int read = await input.ReadAsync(buffer.AsMemory(0, wanted), lease.Token);
                if (read == 0) throw new ApiError(400, "Request body ended early.");
                await output.WriteAsync(buffer.AsMemory(0, read), lease.Token);
                digest.AppendData(buffer, 0, read);
                next += read;
                lease.Report(next);
            }
            var hash = Convert.ToHexStringLower(digest.GetHashAndReset());
            if (expectedHash != null && hash != expectedHash)
                throw new ApiError(422, "SHA-256 mismatch.");
            await output.FlushAsync(lease.Token);
            output.Flush(flushToDisk: true);
            return hash;
        }
        catch
        {
            output.SetLength(offset);
            lease.Report(offset);
            throw;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static async Task<string> Digest(string path, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token));
    }
}
