using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EasyNetdisk.Setup
{
    internal sealed class Dialog
    {
        readonly Installer setup;
        readonly bool remove;
        readonly Window window;
        readonly TextBlock title, caption, location, label;
        readonly CheckBox desktop;
        readonly Button next, back;
        readonly ProgressBar progress;
        bool busy, done;

        static Stream Resource(string key)
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream(key);
        }

        static BitmapImage Artwork(string key)
        {
            using (var stream = Resource(key))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        internal Dialog(Installer installer, bool uninstall)
        {
            setup = installer;
            remove = uninstall;
            using (var template = Resource("Window.xaml")) window = (Window)XamlReader.Load(template);
            window.Title = remove ? "卸载 EasyNetdisk" : "安装 EasyNetdisk";
            ((Border)window.FindName("Sky")).Background = new ImageBrush(Artwork("sky.jpg"))
            { Stretch = Stretch.UniformToFill };
            ((Image)window.FindName("Logo")).Source = Artwork("wing.png");
            ((TextBlock)window.FindName("Version")).Text = "v" + Build.Version + "  ·  Windows x64";
            title = (TextBlock)window.FindName("Heading");
            caption = (TextBlock)window.FindName("Caption");
            location = (TextBlock)window.FindName("Location");
            label = (TextBlock)window.FindName("LocationLabel");
            desktop = (CheckBox)window.FindName("Desktop");
            next = (Button)window.FindName("Next");
            back = (Button)window.FindName("Back");
            progress = (ProgressBar)window.FindName("Progress");
            location.Text = setup.Root;
            location.ToolTip = location.Text;
            desktop.IsChecked = !setup.Installed || setup.DesktopLink;
            string space = Math.Ceiling(Build.Bytes / 1048576d).ToString("N0") + " MB";
            if (remove)
            {
                title.Text = "确认卸载？";
                caption.Text = "将移除客户端和快捷方式，保留云端文件以及本地下载的内容。";
                label.Text = "程序位置";
                desktop.Visibility = Visibility.Collapsed;
                next.Content = "确认卸载";
            }
            else
            {
                title.Text = setup.Installed ? "更新网盘客户端" : "安装网盘客户端";
                caption.Text = "仅为当前 Windows 用户安装，占用约 " + space + " 磁盘空间。请先关闭已运行的客户端。";
                next.Content = setup.Installed ? "立即更新" : "立即安装";
                next.IsDefault = true;
            }
            next.Click += Run;
            back.Click += (s, e) => window.Close();
            window.Closing += (s, e) => e.Cancel = busy;
        }

        internal Window View { get { return window; } }

        private async void Run(object sender, RoutedEventArgs e)
        {
            if (busy) return;
            if (done)
            {
                if (!remove)
                {
                    try { Process.Start(new ProcessStartInfo(setup.Executable) { WorkingDirectory = setup.Root }); }
                    catch (Exception error) { MessageBox.Show(window, error.Message, "无法打开客户端"); return; }
                }
                window.Close();
                return;
            }
            busy = true;
            bool createLink = desktop.IsChecked == true;
            next.IsEnabled = back.IsEnabled = false;
            desktop.Visibility = Visibility.Collapsed;
            progress.Visibility = Visibility.Visible;
            title.Text = remove ? "正在卸载" : "正在安装";
            caption.Text = remove ? "正在移除程序文件和快捷方式。" : "正在校验安装包并写入文件，请稍候。";
            IProgress<int> report = new Progress<int>(value => progress.Value = value);
            try
            {
                string leftovers = await Task.Run(() => remove
                    ? setup.Uninstall(report.Report) : setup.Install(createLink, report.Report));
                title.Text = remove ? "已完成卸载" : "安装完成";
                caption.Text = remove ? "已移除 EasyNetdisk 客户端。" : "现在可以打开 EasyNetdisk，登录你的网盘。";
                if (leftovers != null)
                {
                    label.Text = "保留的文件";
                    location.Text = leftovers;
                    location.ToolTip = leftovers;
                    caption.Text = "已保留修改过或正在使用的文件，可在下方目录中查看。";
                }
                progress.Value = 100;
                next.Content = remove ? "完成" : "打开 EasyNetdisk";
                back.Content = "关闭";
                if (remove) back.Visibility = Visibility.Hidden;
                done = true;
            }
            catch (Exception ex)
            {
                title.Text = remove ? "卸载未完成" : "安装未完成";
                caption.Text = "请检查程序占用和安装目录后重试。";
                next.Content = "重试";
                progress.Visibility = Visibility.Collapsed;
                if (!remove) desktop.Visibility = Visibility.Visible;
                MessageBox.Show(window, ex.Message, title.Text, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                busy = false;
                next.IsEnabled = back.IsEnabled = true;
            }
        }

#if !SMOKE
        [STAThread]
        static int Main()
        {
            try
            {
                var setup = new Installer();
#if REMOVE
                const bool remove = true;
                string current = Assembly.GetExecutingAssembly().Location;
                // Run the confirmation dialog from a unique per-user temporary directory
                // so the installed copy can be removed without scheduling a reboot.
                if (String.Equals(current, Path.Combine(setup.Root, Installer.Uninstaller), StringComparison.OrdinalIgnoreCase))
                {
                    string folder = Path.Combine(Path.GetTempPath(), "EasyNetdisk-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(folder);
                    string helper = Path.Combine(folder, Installer.Uninstaller);
                    File.Copy(current, helper);
                    Process.Start(new ProcessStartInfo(helper) { WorkingDirectory = folder });
                    return 0;
                }
#else
                const bool remove = false;
#endif
                bool first;
                using (var mutex = new Mutex(true, @"Local\EasyNetdisk.PerUserSetup", out first))
                {
                    if (!first) { MessageBox.Show("安装程序正在运行。", "EasyNetdisk"); return 1; }
                    return new Application().Run(new Dialog(setup, remove).View);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "EasyNetdisk", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }
        }
#endif
    }
}
