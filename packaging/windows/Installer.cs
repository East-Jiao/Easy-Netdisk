using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace EasyNetdisk.Setup
{
    // Both Setup and Uninstall use the same per-user destination. No path from the
    // command line, the registry or a shortcut can become a deletion target.
    internal sealed class Installer
    {
        const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\EasyNetdisk";
        const string Manifest = ".easynetdisk-files-v1";
        const string Client = "EasyNetdisk.Client.exe";
        const string Header = "EasyNetdisk Windows package v1";
        internal const string Uninstaller = "EasyNetdisk.Uninstall.exe";
        private readonly string desktop, menu;
        internal readonly string Root;
        internal string Executable { get { return Path.Combine(Root, Client); } }
        internal bool Installed { get { return File.Exists(Path.Combine(Root, Manifest)); } }
        internal bool DesktopLink { get { return OwnedLink(desktop); } }

#if SMOKE
        internal Installer(string test)
        {
            Root = Path.Combine(test, "EasyNetdisk");
            desktop = Path.Combine(test, "Desktop.lnk");
            menu = Path.Combine(test, "Menu.lnk");
        }
#else
        internal Installer()
        {
            Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "Programs", "EasyNetdisk");
            desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "EasyNetdisk.lnk");
            menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "EasyNetdisk.lnk");
        }
#endif

        // An entry is always relative to a fresh staging directory or our installation.
        internal static string Resolve(string root, string relative)
        {
            string name = relative.Replace('/', '\\');
            if (name.IndexOfAny(new[] { ':', '\r', '\n', '\0' }) >= 0 ||
                name.Split('\\').Any(s => s.Length == 0 || s == "." || s == ".." ||
                    s.EndsWith(".") || s.EndsWith(" ") || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException("安装包中包含无效路径。");
            string path = Path.GetFullPath(Path.Combine(root, name));
            if (!path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装文件路径超出指定目录。");
            return path;
        }

        static void CheckDirectory(string path)
        {
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("安装目录包含链接，请先检查文件夹。");
        }

        private static string Hash(Stream stream)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        private static string HashFile(string path)
        {
            using (var file = File.OpenRead(path)) return Hash(file);
        }

        // Verify the package before opening any output file. This detects download
        // damage, not authenticity; distributing a trusted build still requires signing.
        internal static void Extract(string stage, Action<int> progress)
        {
            var manifest = new List<string> { Header };
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("client.zip"))
            {
                if (source == null || Hash(source) != Build.ArchiveHash)
                    throw new InvalidDataException("安装包完整性校验失败，请重新下载。");
                source.Position = 0;
                using (var archive = new ZipArchive(source, ZipArchiveMode.Read))
                {
                    var total = archive.Entries.Count;
                    for (int i = 0; i < total; i++)
                    {
                        var item = archive.Entries[i];
                        string path = Resolve(stage, item.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using (var input = item.Open())
                        using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                        {
                            input.CopyTo(target);
                            if (target.Length != item.Length) throw new InvalidDataException("文件长度异常。");
                        }
                        manifest.Add(HashFile(path) + "|" + item.FullName);
                        progress(5 + (i + 1) * 85 / total);
                    }
                }
            }
            if (!File.Exists(Path.Combine(stage, Client)) || !File.Exists(Path.Combine(stage, Uninstaller)))
                throw new InvalidDataException("安装包中缺少程序文件。");
            File.WriteAllLines(Path.Combine(stage, Manifest), manifest);
        }

        private static Dictionary<string, string> ReadManifest(string root)
        {
            CheckDirectory(root);
            string path = Path.Combine(root, Manifest);
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("目标目录中没有有效的安装清单。请先检查目录中的文件。");
            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 3 || lines[0] != Header) throw new InvalidDataException("安装清单无效。");
            var owned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Skip(1))
            {
                string[] parts = line.Split('|');
                if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit))
                    throw new InvalidDataException("安装清单损坏。");
                string full = Resolve(root, parts[1]);
                for (string dir = Path.GetDirectoryName(full); dir != root; dir = Path.GetDirectoryName(dir))
                    CheckDirectory(dir);
                if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("为保护原文件，已停止处理包含链接的安装目录。");
                owned.Add(full, parts[0]);
            }
            if (!owned.ContainsKey(Path.Combine(root, Client)) || !owned.ContainsKey(Path.Combine(root, Uninstaller)))
                throw new InvalidDataException("安装清单缺少程序文件。");
            return owned;
        }

        // Never recursively remove the installation. Preserve modified files and any
        // user-created content, even when the publisher replaces the whole application.
        private static bool RemoveOwned(string root, Action<int> progress)
        {
            var files = ReadManifest(root);
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int i = 0;
            foreach (var item in files)
            {
                if (File.Exists(item.Key) && HashFile(item.Key) == item.Value) File.Delete(item.Key);
                for (string dir = Path.GetDirectoryName(item.Key); dir != root; dir = Path.GetDirectoryName(dir))
                    dirs.Add(dir);
                progress(10 + (++i * 85 / files.Count));
            }
            foreach (string dir in dirs.OrderByDescending(d => d.Length))
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            File.Delete(Path.Combine(root, Manifest));
            if (Directory.EnumerateFileSystemEntries(root).Any()) return false;
            Directory.Delete(root);
            return true;
        }

        private static dynamic Shortcut(string path)
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
            return shell.CreateShortcut(path);
        }

        private bool OwnedLink(string path)
        {
            return File.Exists(path) && String.Equals((string)Shortcut(path).TargetPath, Executable,
                StringComparison.OrdinalIgnoreCase);
        }

        private void SetLink(string path, bool enabled)
        {
            if (File.Exists(path) && !OwnedLink(path)) return;
            if (!enabled) { if (File.Exists(path)) File.Delete(path); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            dynamic link = Shortcut(path);
            link.TargetPath = Executable;
            link.WorkingDirectory = Root;
            link.IconLocation = Path.Combine(Root, "EasyNetdisk.ico") + ",0";
            link.Description = "EasyNetdisk";
            link.Save();
        }

        private void Register(bool addDesktop)
        {
            SetLink(menu, true);
            SetLink(desktop, addDesktop);
#if !SMOKE
            using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                key.SetValue("DisplayName", "EasyNetdisk");
                key.SetValue("DisplayVersion", Build.Version);
                key.SetValue("InstallLocation", Root);
                key.SetValue("DisplayIcon", Path.Combine(Root, "EasyNetdisk.ico"));
                key.SetValue("UninstallString", "\"" + Path.Combine(Root, Uninstaller) + "\"");
                key.SetValue("NoModify", 1);
                key.SetValue("NoRepair", 1);
                key.SetValue("EstimatedSize", (int)(Build.Bytes / 1024));
            }
#endif
        }

        private void Unregister()
        {
            SetLink(menu, false);
            SetLink(desktop, false);
#if !SMOKE
            using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath))
            {
                if (key == null || !String.Equals((string)key.GetValue("InstallLocation"), Root,
                    StringComparison.OrdinalIgnoreCase)) return;
            }
            Registry.CurrentUser.DeleteSubKey(RegistryPath, false);
#endif
        }

        private void CheckIdle()
        {
            if (!File.Exists(Executable)) return;
            try { using (File.Open(Executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
            catch (IOException) { throw new IOException("请先退出正在运行的 EasyNetdisk，再重试。"); }
        }

        internal string Install(bool addDesktop, Action<int> progress)
        {
            string parent = Path.GetDirectoryName(Root);
            CheckDirectory(parent);
            Directory.CreateDirectory(parent);
            bool update = Directory.Exists(Root);
            if (update) { ReadManifest(Root); CheckIdle(); }
            bool hadDesktop = DesktopLink;
            string stage = Root + ".new-" + Guid.NewGuid().ToString("N");
            string previous = Root + ".old-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(stage);
            try
            {
                Extract(stage, progress);
                if (update) Directory.Move(Root, previous);
                try
                {
                    Directory.Move(stage, Root);
                    Register(addDesktop);
                }
                catch
                {
                    if (!Directory.Exists(stage)) Directory.Move(Root, stage);
                    if (update) { Directory.Move(previous, Root); Register(hadDesktop); }
                    else Unregister();
                    throw;
                }
            }
            finally
            {
                // Only the unique staging directory created above is disposable in full.
                if (Directory.Exists(stage))
                {
                    CheckDirectory(stage);
                    Directory.Delete(stage, true);
                }
            }
            if (update)
            {
                try { if (!RemoveOwned(previous, i => { })) return previous; }
                catch (IOException) { return previous; }
                catch (UnauthorizedAccessException) { return previous; }
            }
            progress(100);
            return null;
        }

        internal string Uninstall(Action<int> progress)
        {
            ReadManifest(Root);
            CheckIdle();
            bool clean = RemoveOwned(Root, progress);
            Unregister();
            progress(100);
            return clean ? null : Root;
        }
    }
}
