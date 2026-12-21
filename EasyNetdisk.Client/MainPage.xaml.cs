namespace EasyNetdisk.Client;

public partial class MainPage : ContentPage
{
    const string Site = "https://hydranemo.cn";
    const string SessionKey = "easy-session-v1";
    DiskClient? api;
    TransferEngine? jobs;
    UserInfo? user;
    DiskClient Api => api ?? throw new DiskException("请先登录");
    TransferEngine Jobs => jobs ?? throw new DiskException("请先登录");
    bool wide, started, dual, registering;
    int tab;
    readonly Pane left = new(), right = new();
    Pane active;
    string account = "", secret = "", invite = "";
    StorageSummary? usage;
    ContentView body = new();
    readonly HashSet<string> completed = [];
    static Task Do(Action a) { a(); return Task.CompletedTask; }
    public MainPage()
    {
        InitializeComponent();
        active = left;
        SizeChanged += (_, _) =>
        {
            bool desktop = Width >= 860;
            if (wide == desktop) return;
            wide = desktop;
            if (!started) return;
            if (user == null) LoginView(); else { ShellView(); if (Split) _ = Safe(RefreshBoth); }
        };
#if ANDROID
        AndroidFiles.SharesReady+=ReceiveShares;
        AndroidFiles.ShareFailed+=Toast;
#endif
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started) return;
        started = true; wide = Width >= 860;
#if DEBUG && WINDOWS
        if (Environment.GetEnvironmentVariable("EASYNETDISK_UI_SMOKE") == "1" &&
            Directory.Exists(Environment.GetEnvironmentVariable("Disk__Root")))
        {
            await SmokeAsync();
            return;
        }
#endif
        LoginView();
        await Safe(async () =>
        {
            string? token = null;
            try { token = await SecureStorage.Default.GetAsync(SessionKey); } catch { }
            if (string.IsNullOrEmpty(token) || api != null) return;
            var old = new DiskClient(Site, token);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var me = await old.MeAsync(timeout.Token);
                if (api == null && !authorizing) await Enter(old, me);
            }
            catch (DiskException e) when (e.StatusCode == 401) { Forget(); }
            finally { if (api != old) old.Dispose(); }
        });
    }
    static void Forget() { try { SecureStorage.Default.Remove(SessionKey); } catch { } }
    bool authorizing;
    void LoginView()
    {
        var name = new Entry { Placeholder = "用户名", Text = account, MaxLength = 64, ReturnType = ReturnType.Next };
        var pass = new Entry { Placeholder = registering ? "密码 · 至少 12 位" : "密码", Text = secret, MaxLength = 256, IsPassword = true, ReturnType = ReturnType.Go };
        var code = new Entry { Placeholder = "注册邀请码", Text = invite, IsVisible = registering, ReturnType = ReturnType.Go };
        name.TextChanged += (_, e) => account = e.NewTextValue;
        pass.TextChanged += (_, e) => secret = e.NewTextValue;
        code.TextChanged += (_, e) => invite = e.NewTextValue;
        name.Completed += (_, _) => pass.Focus();
        var feedback = Note("", 13, Pink); feedback.IsVisible = false;
        var visible = Icon("eye", "显示或隐藏密码", () => Do(() => pass.IsPassword = !pass.IsPassword), "#F5F9FF", 34);
        var logo = Row("50,*", 11, Pic("wing", 50), Txt("EasyNetdisk", 23, Ink, true));
        Button go = null!; go = Act(registering ? "创建账号" : "登  录", Submit, Blue, Paper, 50);
        async Task Submit()
        {
            if (authorizing || user != null) return;
            var client = new DiskClient(Site);
            try
            {
                authorizing = true; feedback.IsVisible = false;
                if (string.IsNullOrWhiteSpace(account) || string.IsNullOrWhiteSpace(secret)) throw new ArgumentException("请填写用户名和密码");
                if (registering && secret.Length < 12) throw new ArgumentException("密码至少需要 12 个字符");
                if (registering && string.IsNullOrWhiteSpace(invite)) throw new ArgumentException("请填写注册邀请码");
                go.Text = "正在连接…";
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var session = registering ? await client.RegisterAsync(account, secret, invite.Trim(), timeout.Token) : await client.LoginAsync(account, secret, timeout.Token);
                if (user != null) return;
                try { await SecureStorage.Default.SetAsync(SessionKey, session.Token); } catch { Toast("设备安全存储不可用，下次请重新登录"); }
                await Enter(client, new UserInfo(session.UserId, session.Username));
            }
            catch (Exception e)
            {
                feedback.Text = e is DiskException or ArgumentException ? e.Message : "无法连接服务器，请检查网络后重试";
                feedback.IsVisible = true;
            }
            finally
            {
                if (client != api) client.Dispose();
                go.Text = registering ? "创建账号" : "登  录"; authorizing = false;
            }
        }
        pass.Completed += async (_, _) => { if (registering) code.Focus(); else await Submit(); };
        code.Completed += async (_, _) => await Submit();
        var change = Act(registering ? "已有账号？返回登录" : "使用邀请码注册", () => Do(() => { if (!authorizing) { registering = !registering; LoginView(); } }), Paper, Blue);
        var codeBox = Field("ticket", code); codeBox.IsVisible = registering;
        var title = Txt(registering ? "创建你的账号" : "欢迎回来", 28, Ink, true);
        var form = Col(15, logo, new BoxView { HeightRequest = 6, Color = Colors.Transparent }, title,
             Txt(registering ? "用邀请码加入私人云盘" : "登录你的私人云盘", 14, Muted),
             Field("user", name), Field("key", pass, visible), codeBox, feedback, go, change);
        form.VerticalOptions = LayoutOptions.Center;
        var scene = new Image { Source = "sky.jpg", Aspect = Aspect.AspectFill };
        View panel;
        if (wide)
        {
            var art = Card(scene, Ice, 21);
            var login = Card(form, Paper, 22, new Thickness(42, 15));
            panel = Card(Row("*,430", 0, art, login), Paper, 29, new Thickness(9));
            panel.HeightRequest = registering ? 590 : 554;
            panel.MaximumWidthRequest = 1000;
        }
        else
        {
            var art = Card(scene, Ice, 20); art.HeightRequest = 126;
            panel = Card(Col(18, art, form), Paper, 27, new Thickness(22)); panel.MaximumWidthRequest = 455;
        }
        panel.VerticalOptions = LayoutOptions.Center;
        panel.Shadow = new Shadow { Brush = new SolidColorBrush(C("#6A96CE")), Radius = 32, Opacity = .16f, Offset = new Point(0, 12) };
        Surface.Content = new ScrollView { Content = new Grid { Children = { panel }, Padding = wide ? new Thickness(36) : new Thickness(14, 18) } };
        panel.Opacity = .1; _ = panel.FadeToAsync(1, 220);
    }
    async Task Enter(DiskClient client, UserInfo me)
    {
        var engine = new TransferEngine(client, me.UserId, FileSystem.AppDataDirectory);
        api = client; user = me; jobs = engine; secret = invite = ""; registering = false;
        left.Reset(); right.Reset(); trash.Reset(); active = left; tab = 0;
        completed.Clear();
        foreach (var j in engine.Tasks.Where(j => j.State == TransferState.Completed)) completed.Add(j.Id);
        jobs.Changed += JobChanged;
        ShellView(); await Safe(RefreshBoth);
#if ANDROID
        ReceiveShares();
#endif
    }
    public async void Shutdown()
    {
        Close();
#if ANDROID
        AndroidFiles.SharesReady-=ReceiveShares;AndroidFiles.ShareFailed-=Toast;
#endif
        if (jobs != null) { jobs.Changed -= JobChanged; try { await jobs.DisposeAsync(); } catch { } }
        api?.Dispose();
    }
    bool signingOut;
    async Task Exit(bool all = false, bool revoked = false)
    {
        if (!revoked && !await DisplayAlertAsync("退出登录", all ? "所有设备将需要重新登录。" : "未完成的任务将暂停。", "退出", "取消")) return;
        if (!revoked)
        {
            try { using var t = new CancellationTokenSource(6000); await Api.LogoutAsync(all, t.Token); }
            catch { if (!await DisplayAlertAsync("服务器未确认退出", "只能清除本机登录，服务器令牌可能仍有效。", "本机退出", "取消")) return; }
        }
        if (signingOut || jobs == null) return;
        signingOut = true;
        var engine = jobs;
        try
        {
            Forget(); Close(); engine.Changed -= JobChanged; await engine.DisposeAsync();
        }
        finally
        {
            jobs = null; api?.Dispose(); api = null; user = null; usage = null;
            taskViews.Clear(); body.Content = null; LoginView(); signingOut = false;
        }
    }

    static readonly string[] tabs = ["我的文件", "传输列表", "回收站", "我的"];
    static readonly string[] marks = ["folder", "tasks", "bin", "user"];
    internal void OpenTasks() { if (user != null) Navigate(1); }
    void Navigate(int to) { Close(); tab = to; ShellView(); if (tab == 0 || tab == 2 || tab == 3) _ = Safe(RefreshBoth); }
    void ShellView()
    {
        if (user == null) return;
        var items = tabs.Select((s, i) =>
        {
            var t = Txt(s, wide ? 15 : 12, i == tab ? Blue : Muted, i == tab); t.HorizontalTextAlignment = wide ? TextAlignment.Start : TextAlignment.Center;
            var icon = Pic("ic_" + marks[i], 22);
            View content = wide ? Row("24,*", 12, icon, t) : Col(3, icon, t);
            return (View)Tap(Card(content, tab == i ? "#E0EDFF" : "#00FFFFFF", 15, wide ? new Thickness(17, 14) : new Thickness(2, 6)), () => Do(() => Navigate(i)));
        }).ToArray();
        body = new ContentView();

        var panel = Card(body, Paper, 22, new Thickness(wide ? 22 : 12, 16));
        if (wide)
        {
            var brand = Row("42,*", 7, Pic("wing", 42), Txt("EasyNetdisk", 20, Ink, true));
            var sidebar = StackGrid("a,a,*,a", 29, brand, Col(7, items), new Grid(), UsageBox());
            sidebar.Padding = new Thickness(4, 12);
            Surface.Content = new Grid { Padding = new Thickness(20), Children = { Row("192,*", 19, sidebar, panel) } };
        }
        else
        {
            var nav = Card(Row("*,*,*,*", 2, items), Paper, 19, new Thickness(4));
            Surface.Content = new Grid { Padding = new Thickness(6), Children = { StackGrid("*,a", 6, panel, nav) } };
        }
        Paint();
        panel.TranslationY = 5; _ = panel.TranslateToAsync(0, 0, 170, Easing.CubicOut);
    }
    Label meterText = Txt(""); ProgressBar gauge = new();
    View UsageBox()
    {
        meterText = Txt("", 12, Muted);
        gauge = new ProgressBar { ProgressColor = C(Blue), BackgroundColor = C("#DDEAFF"), HeightRequest = 6 };
        SetMeter();
        return Card(Col(10, Row("*,22", 6, Txt("存储空间", 14, Ink, true), Pic("ic_cloud")), gauge, meterText), Paper, 18, new Thickness(14));
    }
    void SetMeter()
    {
        if (usage == null) { meterText.Text = "读取中…"; return; }
        meterText.Text = $"{Bytes(usage.UsedBytes)} / {Bytes(usage.QuotaBytes)}";
        gauge.Progress = (double)usage.UsedBytes / Math.Max(1, usage.QuotaBytes);
    }
    bool Split => dual && wide && tab == 0;
    void Paint()
    {
        if (user == null) return;
        body.Content = tab switch { 1 => TaskList(), 2 => Files(trash), 3 => Account(), _ => Split ? Row("*,1,*", 13, Files(left), new BoxView { Color = C(Line) }, Files(right)) : Files(active) };
    }
    View Account()
    {
        var u = user!;
        var s = Col(16, Txt("我的账号", 24, Ink, true),
          Card(Row("64,*", 14, Pic("wing", 64), Col(5, Txt(u.Username, 19, Ink, true), Txt("hydranemo.cn", 13, Muted))), Ice, 18, new Thickness(14)),
          UsageBox(), Note(usage == null ? "" : $"可用 {Bytes(usage.AvailableBytes)}     ·     回收站 {Bytes(usage.TrashBytes)}     ·     {usage.Files} 个文件"),
          Menu("key", "修改密码", () => Do(Password)),
          Menu("user", "退出其他设备及本机", () => Exit(true)),
          Menu("close", "退出登录", () => Exit(), true), Note("EasyNetdisk   ·   0.3.0"));
#if WINDOWS
        s.Insert(4,Menu("download","打开下载目录",()=>Do(Desktop.Downloads)));
        s.Insert(5,Menu("cloud","最小化到托盘",()=>Do(Desktop.Hide)));
#endif
        return new ScrollView { Content = s };
    }
    void Password()
    {
        var current = new Entry { IsPassword = true, Placeholder = "原密码" };
        var next = new Entry { IsPassword = true, Placeholder = "新密码，至少 12 位" };
        Modal("修改密码", Col(12, Field("key", current), Field("key", next), Act("更新并重新登录", async () =>
        {
            await Api.ChangePasswordAsync(current.Text ?? "", next.Text ?? ""); await Exit(revoked: true);
        })));
    }
    protected override bool OnBackButtonPressed()
    {
        if (Veil.IsVisible) { Close(); return true; }
        if (user != null)
        {
            if (tab != 0) { Navigate(0); return true; }
            if (active.Path.Count > 0 || active.Query != "" || active.Picking) { _ = Safe(() => Back(active)); return true; }
        }
        if (registering) { registering = false; LoginView(); return true; }
        return base.OnBackButtonPressed();
    }
}

