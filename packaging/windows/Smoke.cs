using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EasyNetdisk.Setup
{
    internal static class Smoke
    {
        private static void Assert(bool ok, string label)
        {
            if (!ok) throw new InvalidDataException(label);
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                var test = new Installer(dir);
                new Application();
                var view = (FrameworkElement)new Dialog(test, false).View.Content;
                var size = new Size(view.Width, view.Height);
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(Path.Combine(dir, "preview.png"))) png.Save(stream);
                foreach (string bad in new[] { @"..\escape", @"C:\outside", @"dir/../file", "name:stream", @"\\host\path" })
                {
                    bool rejected = false;
                    try { Installer.Resolve(test.Root, bad); } catch (InvalidDataException) { rejected = true; }
                    Assert(rejected, bad);
                }
                Action<int> report = i => {};
                Assert(test.Install(true, report) == null, "Install");
                Assert(test.Installed && File.Exists(test.Executable) && test.DesktopLink, "Desktop link");
                Assert(File.Exists(Path.Combine(dir, "Menu.lnk")), "Menu link");
                Assert(test.Install(false, report) == null && !test.DesktopLink, "Upgrade");
                Assert(test.Uninstall(report) == null && !Directory.Exists(test.Root), "Uninstall");
                Assert(!File.Exists(Path.Combine(dir, "Menu.lnk")), "Shortcut removal");

                test.Install(true, report);
                string userFile = Path.Combine(test.Root, "private.txt");
                string changed = Path.Combine(test.Root, "Assets", "images", "photo.cfg");
                File.WriteAllText(userFile, "user file");
                File.WriteAllText(changed, "changed file");
                Assert(test.Uninstall(report) == test.Root && File.Exists(userFile) && File.Exists(changed),
                    "Preserve unowned and edited files");
                bool refused = false;
                try { test.Install(true, report); } catch (IOException) { refused = true; }
                Assert(refused && File.Exists(userFile), "Refuse non-owned folder");
                Console.WriteLine("PASS UI, path guards, install, links, upgrade, uninstall, data preservation");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
