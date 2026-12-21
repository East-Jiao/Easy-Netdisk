global using EasyNetdisk.Core;
global using static EasyNetdisk.Client.Ui;
global using Box = Microsoft.Maui.Controls.Border;
global using DiskEntry = EasyNetdisk.Core.FileEntry;
using RoundRectangle = Microsoft.Maui.Controls.Shapes.RoundRectangle;

namespace EasyNetdisk.Client;

internal static class Ui
{
    public const string Ink = "#193658", Muted = "#69819F", Blue = "#417CFA", Ice = "#EDF5FF",
        Pink = "#EB6497", Blush = "#FFEEF5", Paper = "#FFFFFF", Line = "#DEEBFA";
    public static Color C(string s) => Color.FromArgb(s);
    public static Label Txt(string text, double size = 14, string color = Ink, bool bold = false) =>
        new()
        {
            Text = text,
            TextColor = C(color),
            FontSize = size,
            FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            VerticalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1
        };
    public static Label Note(string text, double size = 13, string color = Muted)
    {
        var l = Txt(text, size, color); l.MaxLines = -1; l.LineBreakMode = LineBreakMode.WordWrap; l.LineHeight = 1.25; return l;
    }
    public static Image Pic(string name, double size = 21) =>
        new() { Source = name + ".png", WidthRequest = size, HeightRequest = size, Aspect = Aspect.AspectFit, VerticalOptions = LayoutOptions.Center };
    public static Box Card(View content, string fill = Paper, int radius = 16, Thickness padding = default, string? stroke = null) =>
        new()
        {
            Content = content,
            StrokeShape = new RoundRectangle { CornerRadius = radius },
            StrokeThickness = stroke == null ? 0 : 1,
            Stroke = stroke == null ? null : new SolidColorBrush(C(stroke)),
            BackgroundColor = C(fill),
            Padding = padding
        };
    public static T Place<T>(this T view, Grid parent, int col = 0, int row = 0) where T : View
    {
        parent.Add(view, col, row); return view;
    }
    public static Grid Row(string columns, double gap, params View[] views)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(columns.Split(',').Select(v => new ColumnDefinition(Dim(v))).ToArray()), ColumnSpacing = gap };
        for (var i = 0; i < views.Length; i++) g.Add(views[i], i, 0);
        return g;
    }
    public static Grid StackGrid(string rows, double gap, params View[] views)
    {
        var g = new Grid { RowDefinitions = new RowDefinitionCollection(rows.Split(',').Select(v => new RowDefinition(Dim(v))).ToArray()), RowSpacing = gap };
        for (var i = 0; i < views.Length; i++) g.Add(views[i], 0, i);
        return g;
    }
    static GridLength Dim(string d) => d == "*" ? GridLength.Star : d == "a" ? GridLength.Auto : new GridLength(int.Parse(d));
    public static VerticalStackLayout Col(double gap, params View[] views)
    {
        var s = new VerticalStackLayout { Spacing = gap }; foreach (var v in views) s.Add(v); return s;
    }
    public static string Bytes(long n)
    {
        double b = n; int i = 0;
        while (b >= 1024 && i < 4) { i++; b /= 1024; }
        return b.ToString(i == 0 ? "0" : "0.##") + " " + new[] { "B", "KB", "MB", "GB", "TB" }[i];
    }
    public static string FileKind(DiskEntry e) => e.IsDir ? "folder" : System.IO.Path.GetExtension(e.Name).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" => "photo",
        ".mkv" or ".avi" or ".mov" or ".mp4" or ".webm" => "video",
        ".mp3" or ".wav" or ".flac" or ".m4a" => "music",
        ".doc" or ".docx" or ".txt" or ".md" or ".pdf" => "doc",
        ".xls" or ".xlsx" or ".csv" => "sheet",
        ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => "pack",
        _ => "file"
    };
}

public partial class MainPage
{
    internal async Task Safe(Func<Task> action)
    {
        var session = api;
        try { await action(); }
        catch (DiskException ex) when (ex.StatusCode == 401 && session != null && api == session && !signingOut)
        {
            await Exit(revoked: true);
            Toast("登录已失效，请重新登录");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            var message = ex is DiskException or IOException or UnauthorizedAccessException or ArgumentException
                ? ex.Message : "操作失败，请检查网络和文件权限";
            System.Diagnostics.Debug.WriteLine(ex);
            if (Veil.IsVisible) await DisplayAlertAsync("操作提醒", message, "知道了"); else Toast(message);
        }
    }

    int _toast;
    internal async void Toast(string message)
    {
        var version = ++_toast;
        Message.Text = message;
        ToastBox.IsVisible = true;
        ToastBox.Opacity = 0;
        await ToastBox.FadeToAsync(1, 130);
        await Task.Delay(2950);
        if (version != _toast) return;
        await ToastBox.FadeToAsync(0, 140);
        if (version == _toast) ToastBox.IsVisible = false;
    }

    T Tap<T>(T v, Func<Task> action, string label = "", bool animate = true) where T : View
    {
        bool busy = false;
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (busy) return;
            busy = true;
            try
            {
                if (animate) { await v.ScaleToAsync(.965, 55); _ = v.ScaleToAsync(1, 110, Easing.CubicOut); }
                await Safe(action);
            }
            finally { busy = false; }
        };
        v.GestureRecognizers.Add(tap);
        if (label != "")
        {
            SemanticProperties.SetDescription(v, label);
#if WINDOWS
            ToolTipProperties.SetText(v,label);
#endif
        }
#if WINDOWS
        if(animate){
            var ptr=new PointerGestureRecognizer();
            ptr.PointerEntered+=(_,_)=>v.Opacity=.76;
            ptr.PointerExited+=(_,_)=>v.Opacity=1;
            v.GestureRecognizers.Add(ptr);
        }
#endif
        return v;
    }

    Box Icon(string icon, string hint, Func<Task> action, string bg = Ice, int size = 39)
    {
        var b = Card(Pic("ic_" + icon, 20), bg, 12);
        b.HeightRequest = size; b.WidthRequest = size; b.VerticalOptions = LayoutOptions.Center;
        return Tap(b, action, hint);
    }
    Button Act(string title, Func<Task> action, string bg = Blue, string fg = Paper, int height = 42)
    {
        var b = new Button
        {
            Text = title,
            BackgroundColor = C(bg),
            TextColor = C(fg),
            HeightRequest = height,
            MinimumWidthRequest = 0,
            FontAttributes = FontAttributes.Bold,
            Padding = new Thickness(13, 0)
        };
        b.Clicked += async (_, _) => { if (!b.IsEnabled) return; b.IsEnabled = false; try { await Safe(action); } finally { b.IsEnabled = true; } };
        return b;
    }

    Box Field(string icon, Entry field, View? trail = null)
    {
        var view = Row("22,*,a", 9, Pic("ic_" + icon, 20), field, trail ?? new BoxView { WidthRequest = 0 });
        var b = Card(view, "#F5F9FF", 14, new Thickness(14, 0, 7, 0), Line); b.HeightRequest = 50;
        field.Focused += (_, _) => b.Stroke = new SolidColorBrush(C(Blue));
        field.Unfocused += (_, _) => b.Stroke = new SolidColorBrush(C(Line));
        return b;
    }

    Action? _dismiss;
    void Close()
    {
        Veil.IsVisible = false; Sheet.Content = null;
        var done = _dismiss; _dismiss = null; done?.Invoke();
    }
    void Modal(string title, View content, Action? dismissed = null, int width = 410)
    {
        Close(); _dismiss = dismissed;
        Sheet.WidthRequest = Math.Min(width, Math.Max(255, Width - 32));
        Sheet.MaximumHeightRequest = Math.Max(200, Height - 45);
        var header = Row("*,a", 10, Txt(title, 19, Ink, true), Icon("close", "关闭", () => { Close(); return Task.CompletedTask; }, Ice, 34));
        Sheet.Content = StackGrid("a,a", 16, header, new ScrollView { Content = content, MaximumHeightRequest = Math.Max(100, Height - 160) });
        Veil.IsVisible = true;
        Sheet.Scale = .94; _ = Sheet.ScaleToAsync(1, 185, Easing.CubicOut);
    }
    Box Menu(string icon, string title, Func<Task> action, bool danger = false)
    {
        var row = Row("22,*,16", 13, Pic("ic_" + icon), Txt(title, 15, danger ? Pink : Ink), Pic("ic_next", 15));
        return Tap(Card(row, danger ? Blush : "#F5F9FF", 13, new Thickness(15, 13)), async () => { Close(); await action(); });
    }
    void AskName(string title, string initial, Func<string, Task> save)
    {
        var name = new Entry { Text = initial, Placeholder = "请输入名称", MaxLength = 255 };
        async Task Confirm()
        {
            if (string.IsNullOrWhiteSpace(name.Text)) throw new ArgumentException("请输入名称");
            await save(name.Text.Trim()); Close(); await RefreshBoth();
        }
        name.Completed += async (_, _) => await Safe(Confirm);
        Modal(title, Col(14, Field("folder", name), Act("确认", Confirm)));
        name.Focus();
    }
}
