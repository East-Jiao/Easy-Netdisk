namespace EasyNetdisk.Client;

public partial class MainPage
{
    public static string DownloadsPath => Path.Combine(
#if WINDOWS
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","EasyNetdisk"
#else
        FileSystem.AppDataDirectory, "Downloads"
#endif
    );
    static string Staging => Path.Combine(FileSystem.CacheDirectory, "staged");
    static string Clean(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
           name.Contains('/') || name.Contains('\\')) throw new DiskException("无效的文件名");
        return name;
    }
    async Task Pick(Pane p)
    {
        var files = await FilePicker.Default.PickMultipleAsync(new PickOptions { PickerTitle = "选择上传文件" });
        if (files == null) return;
        var paths = new List<string>();
        foreach (var file in files)
        {
#if WINDOWS
            if(File.Exists(file.FullPath)){paths.Add(file.FullPath);continue;}
#endif
            await using var src = await file.OpenReadAsync();
            paths.Add(await Stage(src, file.FileName));
        }
        await QueueUploads(paths, p);
    }

    static async Task<string> Stage(Stream src, string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Staging, Guid.NewGuid().ToString("N")));
        var file = Path.Combine(dir.FullName, Clean(name));
        try
        {
            await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            await src.CopyToAsync(output); return file;
        }
        catch { File.Delete(file); throw; }
    }
    async Task QueueUploads(IEnumerable<string> paths, Pane p)
    {
        int count = 0;
        foreach (var path in paths) { await Jobs.UploadAsync(path, p.Parent); count++; }
        if (count > 0) Toast($"已加入上传队列 · {count} 项");
    }
    async Task Download(IEnumerable<DiskEntry> entries)
    {
        Directory.CreateDirectory(DownloadsPath);
        foreach (var f in entries) await Jobs.DownloadAsync(f, Path.Combine(DownloadsPath, Clean(f.Name)));
        Toast("已加入队列，可在传输列表查看");
    }
    async Task Paste(Pane p)
    {
#if WINDOWS
        var clip=Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
        if(!clip.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))throw new DiskException("剪贴板里没有图片");
        using var bmp=await (await clip.GetBitmapAsync()).OpenReadAsync();
        var decoder=await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(bmp);
        using var image=await decoder.GetSoftwareBitmapAsync();
        using var stream=new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder=await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,stream);
        encoder.SetSoftwareBitmap(image);await encoder.FlushAsync();stream.Seek(0);
        using var data=stream.AsStreamForRead();
        await QueueUploads((string[])[await Stage(data,$"截图-{DateTime.Now:yyyyMMdd-HHmmss}.png")],p);
#elif ANDROID
        var path=await AndroidFiles.PasteAsync();
        await QueueUploads([path],p);
#endif
    }
#if ANDROID
    bool receiving;
    async void ReceiveShares(){
        if(user==null||receiving)return;
        receiving=true;
        try{
            while(AndroidFiles.TakeShares() is {Count:>0} files){
                var dest=active;
                if(await DisplayAlertAsync("接收分享",$"将 {files.Count} 个文件上传至 {dest.Path.LastOrDefault()?.Name??"根目录"}？","上传","取消"))
                    await Safe(()=>QueueUploads(files,dest));
                else foreach(var path in files)TryRemove(path);
            }
        }finally{receiving=false;}
    }
#endif
    static void TryRemove(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (dir == null || !Guid.TryParseExact(Path.GetFileName(dir), "N", out _)) return;
            if (Path.GetDirectoryName(dir) != Staging && Path.GetDirectoryName(dir) != Path.Combine(FileSystem.CacheDirectory, "shared")) return;
            File.Delete(path); Directory.Delete(dir);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    int waiting;
    readonly Dictionary<string, (ProgressBar Bar, Label Text, TransferState State)> taskViews = [];
    void JobChanged()
    {
        if (Interlocked.Exchange(ref waiting, 1) != 0) return;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await Task.Delay(230);
            Interlocked.Exchange(ref waiting, 0);
            if (jobs == null) return;
            var snapshot = jobs.Tasks;
            bool refresh = false;
            foreach (var j in snapshot)
            {
                if (j.State == TransferState.Canceled && j.IsUpload) TryRemove(j.LocalPath);
                if (j.State != TransferState.Completed || !completed.Add(j.Id)) continue;
                if (j.IsUpload) { TryRemove(j.LocalPath); refresh = true; }
                Toast((j.Instant ? "秒传完成" : j.IsUpload ? "已上传" : "已下载") + " · " + j.Name);
            }
            if (tab == 1)
            {
                if (snapshot.Count != taskViews.Count || snapshot.Any(j => !taskViews.TryGetValue(j.Id, out var v) || v.State != j.State)) Paint();
                else foreach (var j in snapshot)
                {
                    var v = taskViews[j.Id]; v.Bar.Progress = j.Progress; v.Text.Text = JobLabel(j);
                }
            }
            if (refresh) await Safe(RefreshBoth);
        });
    }
    static string JobLabel(TransferTask j)
    {
        var state = j.State switch
        {
            TransferState.Paused => "已暂停",
            TransferState.Hashing => "计算摘要",
            TransferState.Running => Bytes((long)j.BytesPerSecond) + "/s",
            TransferState.Verifying => "校验中",
            TransferState.Queued => "排队中",
            TransferState.Completed => j.Instant ? "秒传完成" : "已完成",
            TransferState.Canceled => "已取消",
            _ => "失败 · " + j.Error
        };
        return state + "    " + Bytes(j.Offset) + " / " + Bytes(j.Size);
    }
    View TaskList()
    {
        var list = Col(10);
        taskViews.Clear();
        foreach (var j in Jobs.Tasks.Reverse())
        {
            var text = Txt(JobLabel(j), 12, j.State == TransferState.Failed ? Pink : Muted);
            var bar = new ProgressBar { Progress = j.Progress, ProgressColor = C(j.IsUpload ? Pink : Blue), BackgroundColor = C(Line), HeightRequest = 5 };
            taskViews[j.Id] = (bar, text, j.State);
            var button = j.State switch
            {
                TransferState.Completed => Icon("more", "文件操作", () => Do(() => LocalActions(j))),
                TransferState.Paused => Icon("play", "继续", () => Jobs.ResumeAsync(j.Id)),
                TransferState.Canceled when j.IsUpload && !File.Exists(j.LocalPath) => Icon("board", "已取消", () => Do(() => Toast("缓存已释放，请重新选择文件"))),
                TransferState.Failed or TransferState.Canceled => Icon("refresh", "重试", () => Jobs.RetryAsync(j.Id)),
                _ => Icon("pause", "暂停", () => Jobs.PauseAsync(j.Id))
            };
            var cancel = Icon("close", "取消传输", () => Jobs.CancelAsync(j.Id), Blush);
            cancel.IsVisible = j.State is not (TransferState.Completed or TransferState.Canceled);
            var desc = Col(7, Txt(j.Name, 15, Ink, true), bar, text);
            var row = Row("26,*,a,a", 8, Pic(j.IsUpload ? "ic_upload" : "ic_download"), desc, button, cancel);
            list.Add(Card(row, "#F7FAFF", 16, new Thickness(10, 14)));
            if (j.State == TransferState.Failed) list.Add(Note(j.Error ?? "传输失败", 12, Pink));
        }
        if (taskViews.Count == 0) list.Add(Col(14, Pic("wing", 90), Note("暂无传输任务。上传和下载进度会显示在这里。")));
        var tools = Row("*,a,a,a", 6, Txt("传输列表", 21, Ink, true), Icon("pause", "全部暂停", Jobs.PauseAllAsync),
            Icon("play", "全部继续", Jobs.ResumeAllAsync), Act("清除完成", Jobs.ClearFinishedAsync, Ice, Blue));
        return StackGrid("a,*", 18, tools, new ScrollView { Content = list });
    }
    void LocalActions(TransferTask j)
    {
        var c = Col(10, Note(j.LocalPath));
        if (!File.Exists(j.LocalPath)) { Toast("本机文件已移除"); return; }
        c.Add(Menu("plane", "系统分享", () => Share.Default.RequestAsync(new ShareFileRequest { Title = j.Name, File = new ShareFile(j.LocalPath) })));
        c.Add(Menu("qrcode", "局域网临时链接和二维码", () => LanShare(j)));
#if WINDOWS
        c.Add(Menu("folder","在文件夹中显示",()=>Do(()=>Desktop.Reveal(j.LocalPath))));
#elif ANDROID
        c.Add(Menu("download","另存到系统下载目录",async()=>{await AndroidFiles.ExportAsync(j.LocalPath,j.Name);if(OperatingSystem.IsAndroidVersionAtLeast(29))Toast("已保存到 Download/EasyNetdisk");}));
#endif
        Modal(j.Name, c);
    }
}
