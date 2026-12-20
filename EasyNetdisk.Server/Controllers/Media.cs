using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

public sealed partial class DownloadController
{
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
