using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

[Route("api/transfers")]
public sealed class TransfersController(Store store, TransferQueue queue) : ApiController
{
    private UploadStore Uploads => new(store, UserId);

    [HttpGet]
    public IReadOnlyList<TransferInfo> List()
    {
        var all = queue.List(UserId).ToDictionary(x => x.Id);
        // The staged session survives restarts. At rest its committed offset wins over volatile progress.
        foreach (var session in Uploads.List())
        {
            if (all.TryGetValue(session.Id, out var info) && info.State is "running" or "queued") continue;
            string state = session.Paused ? "paused" : session.Offset == session.Size ? "staged" : "ready";
            all[session.Id] = new(session.Id, "upload", session.Name, session.Offset, session.Size, state, 0, session.Updated);
        }
        return all.Values.OrderByDescending(item => item.Updated).ToArray();
    }

    [HttpGet("{id}")]
    public TransferInfo Get(string id) => List().FirstOrDefault(item => item.Id == id)
        ?? throw new ApiError(404, "Transfer not found.");

    [HttpPost("{id}/pause")]
    public TransferInfo Pause(string id)
    {
        bool exists = Uploads.Pause(id, true);
        var current = queue.Stop(UserId, id, pause: true);
        if (!exists && current == null) throw new ApiError(404, "Transfer not found.");
        return Get(id);
    }

    [HttpPost("{id}/resume")]
    public TransferInfo Resume(string id)
    {
        var current = queue.Resume(UserId, id);
        if (!Uploads.Pause(id, false) && current == null)
            throw new ApiError(404, "Transfer not found.");
        return Get(id);
    }

    [HttpDelete("{id}")]
    public IActionResult Cancel(string id)
    {
        bool removed = Uploads.Remove(id, single: false);
        if (queue.Stop(UserId, id, pause: false) == null && !removed)
            throw new ApiError(404, "Transfer not found.");
        return NoContent();
    }
}
