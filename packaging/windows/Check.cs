using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

// Runs on the build host without executing the installer or the client.
internal static class Check
{
    static void Main(string[] args)
    {
        string[] expected = Directory.GetFiles(args[1], "*", SearchOption.AllDirectories)
            .Select(f => f.Substring(args[1].Length + 1).Replace('\\', '/'))
            .Concat(new[] { "EasyNetdisk.ico", "EasyNetdisk.Uninstall.exe" })
            .OrderBy(n => n, StringComparer.Ordinal).ToArray();
        using (var stream = Assembly.LoadFile(args[0]).GetManifestResourceStream("client.zip"))
        using (var sha = SHA256.Create())
        {
            if (stream == null || BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != Build.ArchiveHash)
                throw new InvalidDataException("The embedded payload did not pass SHA-256 verification.");
            stream.Position = 0;
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var actual = zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal);
                if (!expected.SequenceEqual(actual) || actual.Distinct(StringComparer.OrdinalIgnoreCase).Count() != expected.Length)
                    throw new InvalidDataException("Missing or duplicate payload entries.");
            }
        }
        Console.WriteLine("Verified {0} package entries and payload SHA-256.", expected.Length);
    }
}
