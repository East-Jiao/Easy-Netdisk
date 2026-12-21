using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using QRCoder;

namespace EasyNetdisk.Client;

public partial class MainPage
{
#if ANDROID
    public sealed class LocalNetworkPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [("android.permission.ACCESS_LOCAL_NETWORK", true)];
    }
#endif
    // Explicitly activated, private subnet only. No server credentials or user-controlled paths.
    async Task LanShare(TransferTask item)
    {
        if (!await DisplayAlertAsync("通过局域网分享", "仅在可信 Wi-Fi 中使用。持有链接的人可通过未加密的 HTTP 下载这一个本机文件。关闭弹窗或 10 分钟后停止分享。", "开始分享", "取消")) return;
#if ANDROID
        if(OperatingSystem.IsAndroidVersionAtLeast(37) &&
            await Permissions.RequestAsync<LocalNetworkPermission>() != PermissionStatus.Granted)
            throw new DiskException("分享已取消。仅局域网分享需要附近设备权限。");
#endif
        var local = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork && Private(x.Address))
            ?? throw new IOException("请先连接局域网");
        var listener = new TcpListener(local.Address, 0);
        listener.Start(4);
        using var life = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var url = $"http://{listener.LocalEndpoint}/{key}";
        Action stop = life.Cancel;
        try
        {
            using var data = QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M);
            using var qr = new PngByteQRCode(data);
            var img = qr.GetGraphic(8);
            Modal("扫码下载", Col(12, Txt(item.Name), new Image { Source = ImageSource.FromStream(() => new MemoryStream(img)), HeightRequest = 216 },
                Note("连接相同 Wi-Fi，保持本页打开。10 分钟内有效，关闭即失效。"), Act("复制临时链接", async () => { await Clipboard.Default.SetTextAsync(url); Toast("链接已复制"); })), stop);
            while (!life.IsCancellationRequested)
            {
                using var socket = await listener.AcceptTcpClientAsync(life.Token);
                var peer = ((IPEndPoint)socket.Client.RemoteEndPoint!).Address;
                if (!Private(peer) || !SameSubnet(peer, local)) continue;
                try { await Task.Run(() => SendFile(socket, key, item.LocalPath, life.Token), life.Token); } catch (IOException) { } catch (OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) { }
        finally { listener.Stop(); if (_dismiss == stop) Close(); }

    }
    static bool Private(IPAddress ip) => ip.GetAddressBytes() is [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _];
    static bool SameSubnet(IPAddress peer, UnicastIPAddressInformation local)
    {
        var a = peer.GetAddressBytes(); var b = local.Address.GetAddressBytes(); var mask = local.IPv4Mask.GetAddressBytes();
        return Enumerable.Range(0, 4).All(i => (a[i] & mask[i]) == (b[i] & mask[i]));
    }
    static async Task SendFile(TcpClient socket, string key, string file, CancellationToken life)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(life);
        deadline.CancelAfter(4000);
        var stream = socket.GetStream(); var header = new byte[8192]; int n = 0;
        while (n < header.Length)
        {
            int read = await stream.ReadAsync(header.AsMemory(n), deadline.Token);
            if (read == 0) return;
            n += read; if (header.AsSpan(0, n).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var s = Encoding.ASCII.GetString(header, 0, n);
        if (!s.StartsWith($"GET /{key} HTTP/1.", StringComparison.Ordinal)) return;
        await using var src = File.OpenRead(file);
        var name = Uri.EscapeDataString(Path.GetFileName(file));
        var reply = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nCache-Control: no-store\r\nContent-Disposition: attachment; filename*=UTF-8''{name}\r\nContent-Length: {src.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), life); await src.CopyToAsync(stream, life);
    }
}
