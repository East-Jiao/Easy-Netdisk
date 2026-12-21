using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace EasyNetdisk.Client;

internal static class Desktop
{
    static IntPtr handle;
    static WindowProc? callback;
    static IntPtr previous;
    static MainPage? main;
    const int Notice = 0x8000 + 77;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TrayInfo
    {
        public int cb;
        public IntPtr window;
        public uint id, flags, message;
        public IntPtr icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string tip;
        public uint state, mask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string info;
        public uint version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string title;
        public uint infoFlags;
        public Guid guid;
        public IntPtr balloon;
    }
    delegate IntPtr WindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetProc(IntPtr h, int index, IntPtr proc);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] static extern IntPtr Call(IntPtr proc, IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")] static extern bool Notify(uint cmd, ref TrayInfo data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr ExtractIcon(IntPtr instance, string path, int id);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    static TrayInfo tray;
    public static void Attach(Window window, MainPage page)
    {
        if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window native) return;
        main = page;
        handle = WinRT.Interop.WindowNative.GetWindowHandle(native);
        callback = Dispatch;
        previous = SetProc(handle, -4, Marshal.GetFunctionPointerForDelegate(callback));
        tray = new TrayInfo
        {
            cb = Marshal.SizeOf<TrayInfo>(),
            window = handle,
            id = 1,
            flags = 7,
            message = Notice,
            icon = ExtractIcon(IntPtr.Zero, Environment.ProcessPath!, 0),
            tip = "EasyNetdisk · 单击恢复，右键查看传输"
        };
        window.Destroying += (_, _) => Notify(2, ref tray);
    }
    static IntPtr Dispatch(IntPtr h, uint m, IntPtr w, IntPtr l)
    {
        if (m == Notice && (l == 0x202 || l == 0x205))
        {
            ShowWindow(handle, 9); SetForegroundWindow(handle); Notify(2, ref tray);
            if (l == 0x205) main?.Dispatcher.Dispatch(() => main.OpenTasks());
            return IntPtr.Zero;
        }
        return Call(previous, h, m, w, l);
    }
    public static void Hide()
    {
        if (previous != IntPtr.Zero && Notify(0, ref tray)) ShowWindow(handle, 0);
    }
    public static void Downloads()
    {
        Directory.CreateDirectory(MainPage.DownloadsPath);
        Process.Start(new ProcessStartInfo(MainPage.DownloadsPath) { UseShellExecute = true });
    }
    public static void Reveal(string path) => Process.Start("explorer.exe", "/select,\"" + path + "\"");
    public static void Drop(Grid grid, Func<string[], Task> queue)
    {
        grid.HandlerChanged += (_, _) =>
        {
            if (grid.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement element) return;
            element.AllowDrop = true;
            element.DragOver += (_, e) => { if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy; };
            element.Drop += async (_, e) =>
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
                try
                {
                    var items = await e.DataView.GetStorageItemsAsync();
                    var paths = items.Select(x => x.Path).Where(File.Exists).ToArray();
                    if (paths.Length > 0) await queue(paths); else main?.Toast("请拖入文件，暂不支持文件夹");
                }
                catch { main?.Toast("无法读取拖入的文件"); }
            };
        };
    }
}
