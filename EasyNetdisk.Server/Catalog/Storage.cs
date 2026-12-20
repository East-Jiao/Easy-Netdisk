namespace EasyNetdisk.Server;

public sealed record StorageSummary(
    long QuotaBytes, long AvailableBytes, long ActiveBytes, long TrashBytes, long UploadBytes,
    long Files, long Folders)
{
    public long UsedBytes => ActiveBytes + TrashBytes + UploadBytes;
}

internal sealed partial class Catalog
{
    // Quota counts logical copies (even if blobs are shared), trash and whole upload reservations.
    // Do not report other users' individual sizes or file counts.
    internal StorageSummary Storage(Store store)
    {
        using var cmd = Query("""
            SELECT
                coalesce(sum(size),0),
                coalesce(sum(size) FILTER (WHERE user_id=$owner AND deleted IS NULL),0),
                coalesce(sum(size) FILTER (WHERE user_id=$owner AND deleted IS NOT NULL),0),
                count(*) FILTER (WHERE user_id=$owner AND deleted IS NULL AND is_dir=0),
                count(*) FILTER (WHERE user_id=$owner AND deleted IS NULL AND is_dir=1),
                (SELECT coalesce(sum(size),0) FROM uploads),
                (SELECT coalesce(sum(size-offset),0) FROM uploads),
                (SELECT coalesce(sum(size),0) FROM uploads WHERE user_id=$owner)
            FROM nodes
            """);
        using var r = cmd.ExecuteReader();
        r.Read();
        var quotaLeft = store.QuotaBytes - r.GetInt64(0) - r.GetInt64(5);
        var free = new DriveInfo(store.Root).AvailableFreeSpace;
        var diskLeft = free - store.ReserveBytes - r.GetInt64(6);
        return new(store.QuotaBytes, Math.Max(0, Math.Min(quotaLeft, diskLeft)),
            r.GetInt64(1), r.GetInt64(2), r.GetInt64(7), r.GetInt64(3), r.GetInt64(4));
    }
}
