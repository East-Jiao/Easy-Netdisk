namespace EasyNetdisk.Client;

public partial class MainPage
{
    sealed class Pane
    {
        public readonly List<DiskEntry> Path = [];
        public string? Parent => Path.LastOrDefault()?.Id;
        public string Query = "";
        public int Offset, Sort, Generation;
        public bool Tiles, Picking;
        public FilePage? Page;
        public HashSet<string> Selection = [];
        public void Clear() { Picking = false; Selection.Clear(); }
        public void Reset() { Path.Clear(); Query = ""; Offset = 0; Clear(); Page = null; Generation++; }
    }
    readonly Pane trash = new();
    const int PageSize = 48;
    async Task RefreshBoth()
    {
        var client = Api;
        var data = client.StorageAsync();
        if (tab == 2) await Load(trash);
        else if (tab == 0)
        {
            if (Split) await Task.WhenAll(Load(left), Load(right)); else await Load(active);
        }
        var s = await data;
        if (api != client) return;
        usage = s; SetMeter(); if (tab == 3) Paint();
    }
    async Task Load(Pane p)
    {
        int v = ++p.Generation;
        var client = Api;
        FilePage page;
        try
        {
            page = p == trash ? await client.TrashAsync(p.Offset, PageSize) :
                await client.ListAsync(p.Parent, p.Query, p.Offset, PageSize);
        }
        catch (DiskException ex) when (ex.StatusCode == 404 && p.Parent != null &&
                                       api == client && v == p.Generation)
        {
            // Another pane or device can move the current folder to the trash.
            p.Reset();
            Toast("原文件夹已不可用，已返回根目录");
            await Load(p);
            return;
        }
        if (api != client || v != p.Generation) return;
        if (page.Items.Count == 0 && p.Offset > 0) { p.Offset = 0; await Load(p); return; }
        p.Page = page; p.Selection.IntersectWith(page.Items.Select(x => x.Id)); Paint();
    }
    async Task Back(Pane p)
    {
        if (p.Picking) { p.Clear(); Paint(); return; }
        if (p.Query != "") p.Query = "";
        else if (p.Path.Count > 0) p.Path.RemoveAt(p.Path.Count - 1);
        p.Offset = 0; await Load(p);
    }

    View Files(Pane p)
    {
        bool bin = p == trash;
        var name = bin ? "回收站" : p.Path.LastOrDefault()?.Name ?? "我的文件";
        var title = Txt(name, Split ? 18 : 22, Ink, true);
        var extra = Icon("more", "更多操作", () => Do(() => Options(p)));
        var add = bin ? Act("清空", async () =>
        {
            if (!await DisplayAlertAsync("清空回收站", "所有回收项目将永久删除，无法恢复。", "永久删除", "取消")) return;
            await Api.EmptyTrashAsync(); p.Reset(); await RefreshBoth();
        }, Blush, Pink) : Act("上传", () => Pick(p));
        var prev = Icon("back", "返回上级", () => Back(p)); prev.IsVisible = p.Path.Count > 0 || p.Query != "" || p.Picking;
        var head = Row("a,*,a,a", 8, prev, title, add, extra);
        var entry = new Entry { Text = p.Query, Placeholder = p.Parent == null ? "搜索网盘" : "搜索此目录及子目录", ReturnType = ReturnType.Search };
        async Task Search() { p.Query = entry.Text?.Trim() ?? ""; p.Offset = 0; p.Clear(); await Load(p); }
        entry.Completed += async (_, _) => await Safe(Search);
        var search = Field("lens", entry, Icon("next", "搜索", Search, "#F5F9FF", 32)); search.HeightRequest = 43;
        var split = Icon("split", Split ? "收起双栏" : "双栏浏览", async () =>
        {
            active = p; dual = !dual; Paint(); await RefreshBoth();
        }, Split ? Blush : Ice); split.IsVisible = wide;
        var tools = Row("*,a,a,a", 6, search, Icon("newfolder", "新建文件夹", () => Do(() => NewFolder(p))), Icon(p.Tiles ? "rows" : "grid", "切换视图", () => Do(() => { p.Tiles = !p.Tiles; Paint(); })), split);
        tools.IsVisible = !bin;
        var page = p.Page;
        var info = Txt(p.Picking ? $"已选 {p.Selection.Count} 项" : page == null ? "正在读取…" : $"{page.Total} 项" + (p.Query != "" ? "  ·  搜索结果" : ""), 13, Muted);
        var select = Act(p.Picking ? "完成" : "选择", () => Do(() => { if (p.Picking) p.Clear(); else p.Picking = true; Paint(); }), Ice, Blue, 35);
        var all = Act("全选本页", () => Do(() => { if (page != null) p.Selection = page.Items.Select(x => x.Id).ToHashSet(); Paint(); }), Ice, Blue, 35);
        all.IsVisible = p.Picking;
        var action = Act("操作", () => Do(() => Actions(p)), Blush, Pink, 35); action.IsVisible = p.Picking;
        var sort = Icon("sort", "本页排序", () => Do(() => SortOptions(p)), Paper, 35); sort.IsVisible = !p.Picking;
        var line = Row("*,a,a,a,a,a", 4, info, sort, Icon("refresh", "刷新", RefreshBoth, Paper, 35), all, action, select);
        var list = Col(4);
        if (page != null && page.Items.Count == 0)
        {
            var msg = Txt(bin ? "回收站是空的" : p.Query != "" ? "没有匹配的文件" : "这里还没有文件", 16, Muted, true);
            msg.HorizontalTextAlignment = TextAlignment.Center;
            var art = Card(new Image { Source = "sky.jpg", HeightRequest = 130, WidthRequest = 190, Aspect = Aspect.AspectFill }, Ice, 24);
            art.HorizontalOptions = LayoutOptions.Center;
            var empty = Col(16, art, msg); empty.Margin = new Thickness(0, 38);
            if (!bin && p.Query == "") { var b = Act("选择文件上传", () => Pick(p), Ice, Blue); b.HorizontalOptions = LayoutOptions.Center; empty.Add(b); }
            list.Add(empty);
        }
        if (page != null)
        {
            IEnumerable<DiskEntry> ordered = p.Sort switch
            {
                1 => page.Items.OrderByDescending(x => x.Updated),
                2 => page.Items.OrderByDescending(x => x.Size),
                _ => page.Items
            };
            int columns = wide && !Split ? 5 : 3;
            Grid? strip = null; int i = 0;
            foreach (var file in ordered)
            {
                var row = Cell(p, file);
                if (!p.Tiles) list.Add(row);
                else
                {
                    if (i % columns == 0) { strip = Row(string.Join(",", Enumerable.Repeat("*", columns)), 6); list.Add(strip); }
                    strip!.Add(row, i++ % columns, 0);
                }
            }
            if (page.Total > PageSize)
            {
                var before = Act("上一页", async () => { p.Offset -= PageSize; p.Clear(); await Load(p); }, Ice, Blue);
                var after = Act("下一页", async () => { p.Offset += PageSize; p.Clear(); await Load(p); }, Ice, Blue);
                before.IsEnabled = p.Offset > 0; after.IsEnabled = p.Offset + PageSize < page.Total;
                list.Add(Row("*,a,*", 10, before, Txt($"{p.Offset / PageSize + 1} / {(page.Total + PageSize - 1) / PageSize}"), after));
            }
        }
        var scroll = new ScrollView { Content = list };
        var area = StackGrid("a,a,a,*", 10, head, tools, line, scroll);
#if WINDOWS
        if(!bin)Desktop.Drop(area,paths=>Safe(()=>QueueUploads(paths,p)));
#endif
        return area;
    }

    View Cell(Pane p, DiskEntry file)
    {
        var chosen = p.Selection.Contains(file.Id);
        var check = Icon(p.Picking ? (chosen ? "check" : "select") : "more", p.Picking ? "选择" : "文件菜单",
            () => Do(() => { if (p.Picking) Toggle(); else Actions(p, file); }), chosen ? "#D6E9FF" : "#00FFFFFF", 32);
        void Toggle() { if (!p.Selection.Remove(file.Id)) p.Selection.Add(file.Id); Paint(); }
        var icon = Pic("type_" + FileKind(file), p.Tiles ? 53 : 40);
        var label = Txt(file.Name, p.Tiles ? 13 : 15, Ink, true);
        var time = DateTimeOffset.FromUnixTimeMilliseconds(file.Deleted ?? file.Updated).LocalDateTime.ToString("yyyy-MM-dd  HH:mm");
        var detail = Txt((file.IsDir ? "文件夹" : Bytes(file.Size)) + "   ·   " + time, 12, Muted);
        View core;
        if (p.Tiles)
        {
            label.HorizontalTextAlignment = TextAlignment.Center; core = Col(6, icon, label);
        }
        else core = Row("40,*", 12, icon, Col(3, label, detail));
        var open = Tap(Card(core, "#00FFFFFF", 8), async () =>
        {
            if (p.Picking) { Toggle(); return; }
            if (p == trash) { Actions(p, file); return; }
            if (file.IsDir) { active = p; p.Path.Add(file); p.Query = ""; p.Offset = 0; await Load(p); }
            else if (FileKind(file) == "photo") await Preview(file);
            else Actions(p, file);
        }, animate: false);
        View content = p.Tiles ? Col(0, open, check) : Row("*,32", 4, open, check);
        return Card(content, chosen ? Ice : p.Tiles ? "#F6FAFF" : Paper, 14, new Thickness(7, 7));
    }
    void Options(Pane p)
    {
        var c = Col(8, Menu("refresh", "刷新", RefreshBoth), Menu("select", "批量选择", () => Do(() => { p.Picking = true; Paint(); })));
        if (p != trash)
        {
            c.Add(Menu("newfolder", "新建文件夹", () => Do(() => NewFolder(p))));
            c.Add(Menu("folder", "回到根目录", async () => { p.Reset(); await Load(p); }));
            c.Add(Menu("board", "上传剪贴板图片", () => Paste(p)));
            if (!wide) c.Add(Menu("split", "切换到另一目录页", async () => { active = p == left ? right : left; await Load(active); }));
        }
        Modal(p == trash ? "回收站" : "文件管理", c);
    }
    void SortOptions(Pane p)
    {
        var c = Col(8);
        foreach (var (i, name) in new[] { "默认顺序", "最近修改", "文件从大到小" }.Index())
            c.Add(Menu(i == p.Sort ? "check" : "sort", name, () => Do(() => { p.Sort = i; Paint(); })));
        Modal("本页排序", c);
    }
    void NewFolder(Pane p) => AskName("新建文件夹", "", name => Api.CreateFolderAsync(name, p.Parent));

    void Actions(Pane p, DiskEntry? file = null)
    {
        var chosen = file != null ? [file] : p.Page?.Items.Where(x => p.Selection.Contains(x.Id)).ToList() ?? [];
        if (chosen.Count == 0) { Toast("请先选择文件"); return; }
        var ids = chosen.Select(x => x.Id).ToArray();
        var c = Col(8);
        async Task Run(string op, string? parent = null)
        {
            await Api.BatchAsync(op, ids, parent); p.Clear(); await RefreshBoth(); Toast("操作完成");
        }
        if (p == trash)
        {
            c.Add(Menu("restore", "恢复", () => Run("restore")));
            c.Add(Menu("folder", "恢复到指定目录", () => ChooseFolder("恢复到", id => Run("restore", id))));
            c.Add(Menu("bin", "永久删除", async () =>
            {
                if (await DisplayAlertAsync("永久删除", $"永久删除 {ids.Length} 项？此操作无法撤销。", "删除", "取消")) await Run("purge");
            }, true));
        }
        else
        {
            if (chosen.All(x => !x.IsDir)) c.Add(Menu("download", "下载", () => Download(chosen)));
            if (file != null)
            {
                if (!file.IsDir)
                {
                    if (FileKind(file) == "photo") c.Add(Menu("eye", "图片预览", () => Preview(file)));
                    c.Add(Menu("check", "验证完整性", async () => Toast(await Api.VerifyAsync(file.Id) ? "SHA-256 校验通过" : "校验失败，文件可能已损坏")));
                }
                c.Add(Menu("board", "重命名", () => Do(() => AskName("重命名", file.Name, n => Api.RenameAsync(file.Id, n)))));
            }
            foreach (var (op, title) in new[] { ("copy", "复制"), ("move", "移动") })
            {
                var other = p == left ? right : left;
                if (!wide || Split || other.Path.Count > 0) c.Add(Menu("split", title + (wide ? "到另一栏 · " : "到另一目录页 · ") + (other.Path.LastOrDefault()?.Name ?? "根目录"), () => Run(op, other.Parent)));
                c.Add(Menu(op, title + "到…", () => ChooseFolder(title + "到", id => Run(op, id))));
            }
            c.Add(Menu("bin", "移入回收站", async () =>
            {
                if (await DisplayAlertAsync("移入回收站", $"确认移入 {ids.Length} 项？可在回收站恢复。", "移入", "取消")) await Run("delete");
            }, true));
        }
        Modal(file?.Name ?? $"已选 {ids.Length} 项", c);
    }

    async Task ChooseFolder(string title, Func<string?, Task> save)
    {
        var parents = new List<DiskEntry>();
        async Task Show(int offset = 0)
        {
            var parent = parents.LastOrDefault();
            var files = await Api.ListAsync(parent?.Id, null, offset, 100);
            var c = Col(8, Note("位置  /  " + string.Join(" / ", parents.Select(x => x.Name))),
                Act("确定选择当前目录", async () => { await save(parent?.Id); Close(); }));
            if (parent != null) c.Add(Menu("back", "上一级", async () => { parents.RemoveAt(parents.Count - 1); await Show(); }));
            foreach (var f in files.Items.Where(f => f.IsDir)) c.Add(Menu("folder", f.Name, async () => { parents.Add(f); await Show(); }));
            if (offset > 0) c.Add(Menu("back", "上一页", () => Show(offset - 100)));
            if (offset + 100 < files.Total) c.Add(Menu("next", "下一页", () => Show(offset + 100)));
            Modal(title, c);
        }
        await Show();
    }

    async Task Preview(DiskEntry f)
    {
        if (f.Size > 32L << 20) { Toast("图片超过 32 MB，请下载查看"); return; }
        var bytes = await Api.PreviewAsync(f.Id);
        var image = new Image { Source = ImageSource.FromStream(() => new MemoryStream(bytes)), Aspect = Aspect.AspectFit, HeightRequest = Math.Min(470, Height * .5) };
        Modal(f.Name, Col(12, image, Act("下载原图", async () => { Close(); await Download(new[] { f }); })), width: 690);
    }
}
