using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

public sealed partial class DownloadController
{
    [HttpGet("preview"), HttpHead("preview")]
    public Task Preview(string id, string? transferId) => Send(id, transferId, true);

    // Only send selected binary image types inline. Never render SVG or arbitrary client MIME types.
    private static async Task<string> DetectImage(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[12];
        var count = await stream.ReadAtLeastAsync(header, header.Length, false, ct);
        var data = header.AsSpan(0, count);
        if (data.StartsWith(new byte[] {137, 80, 78, 71, 13, 10, 26, 10})) return "image/png";
        if (data.StartsWith(new byte[] {255, 216, 255})) return "image/jpeg";
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)) return "image/gif";
        if (count == 12 && data.StartsWith("RIFF"u8) && data[8..].SequenceEqual("WEBP"u8))
            return "image/webp";
        throw new ApiError(415, "只支持 PNG、JPEG、GIF 和 WebP 预览");
    }

    [HttpPost("verify")]
    public async Task<IActionResult> Verify(string id, string? transferId)
    {
        var item = Find(id);
        var task = TransferQueue.Id(transferId);
        using var lease = await queue.AcquireAsync(UserId, task, "verify", item.Name,
            0, item.Size, HttpContext.RequestAborted);
        Find(id);
        await using var file = Open(item);
        var actualHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, lease.Token));
        lease.Report(file.Length);
        lease.Complete();
        return Ok(new { valid = item.Hash == actualHash && file.Length == item.Size, item.Hash, actualHash });
    }
}
