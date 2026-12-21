using Android.Content;
using Android.Provider;
namespace EasyNetdisk.Client;

public static partial class AndroidFiles
{
    public static async Task<string> PasteAsync()
    {
        var context = Android.App.Application.Context;
        var clipboard = context.GetSystemService(Context.ClipboardService) as ClipboardManager;
        var uri = clipboard?.PrimaryClip?.GetItemAt(0)?.Uri;
        if (uri == null || Resolver.GetType(uri)?.StartsWith("image/") != true)
            throw new DiskException("剪贴板中没有可读取的图片，请从相册分享");
        return await Task.Run(() => StageAsync(uri));
    }

    public static async Task ExportAsync(string path, string name)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            await Share.Default.RequestAsync(new ShareFileRequest { Title = "另存文件", File = new ShareFile(path) }); return;
        }
        using var values = new ContentValues();
        values.Put("_display_name", SafeName(name));
        values.Put("relative_path", "Download/EasyNetdisk");
        values.Put("is_pending", 1);
        var collection = MediaStore.Downloads.ExternalContentUri!;
        var uri = Resolver.Insert(collection, values) ?? throw new IOException("无法写入下载目录");
        try
        {
            await using (var dst = Resolver.OpenOutputStream(uri) ?? throw new IOException("无法保存文件"))
            await using (var src = File.OpenRead(path)) await src.CopyToAsync(dst);
            values.Clear(); values.Put("is_pending", 0);
            Resolver.Update(uri, values, null, null);
        }
        catch { Resolver.Delete(uri, null, null); throw; }
    }
}
