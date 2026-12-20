using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace EasyNetdisk.Core;

/// <summary>One session and one fixed API origin. Credentials never accompany redirects.</summary>
public sealed partial class DiskClient : IDisposable
{
    private readonly HttpClient _http;
    private string? _token;
    internal string Origin => _http.BaseAddress!.AbsoluteUri;
    internal static WireJson Json => WireJson.Default;
    private const int MaxJson = 1024 * 1024;
    private const int MaxImage = 32 * 1024 * 1024;

    public DiskClient(string baseUrl, string? token = null)
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var root) ||
            (root.Scheme != "https" && !(root.Scheme == "http" && root.IsLoopback)) ||
            root.UserInfo != "" || root.Query != "" || root.Fragment != "" ||
            root.AbsolutePath.TrimEnd('/') is not ("" or "/api"))
            throw new DiskException("请输入 HTTPS 站点地址，例如 https://example.com。仅本机调试允许 HTTP。");

        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(root, "/api/"),
            Timeout = TimeSpan.FromMinutes(10)
        };
        _token = token;
    }

    public void Dispose() => _http.Dispose();

    public Task<SessionInfo> LoginAsync(string username, string password, CancellationToken ct = default) =>
        Authenticate("login", new(username.Trim(), password, null), ct);

    public Task<SessionInfo> RegisterAsync(string username, string password, string? inviteCode = null,
        CancellationToken ct = default) =>
        Authenticate("register", new(username.Trim(), password, inviteCode), ct);

    private async Task<SessionInfo> Authenticate(string path, Credentials value, CancellationToken ct)
    {
        var session = await Call(HttpMethod.Post, "auth/" + path, Json.SessionInfo, ct,
            Body(value, Json.Credentials), anonymous: true).ConfigureAwait(false);
        _token = session.Token;
        return session;
    }

    public Task<UserInfo> MeAsync(CancellationToken ct = default) =>
        Call(HttpMethod.Get, "auth/me", Json.UserInfo, ct);

    public async Task LogoutAsync(bool all = false, CancellationToken ct = default)
    {
        await Empty(HttpMethod.Post, all ? "auth/logout-all" : "auth/logout", ct).ConfigureAwait(false);
        _token = null;
    }

    public async Task ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct = default)
    {
        await Empty(HttpMethod.Post, "auth/password", ct,
            Body(new(currentPassword, newPassword), Json.ChangePassword)).ConfigureAwait(false);
        _token = null;
    }

    private static string Escape(string text) => Uri.EscapeDataString(text);

    private static string Key(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128 ||
            !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new DiskException("文件或任务标识无效。");
        return id;
    }

    // Identical content lengths on Android and Windows, without relying on chunked transfer support.
    private static ByteArrayContent Body<T>(T value, JsonTypeInfo<T> shape)
    {
        var body = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(value, shape));
        body.Headers.ContentType = new("application/json");
        return body;
    }

    private async Task Empty(HttpMethod method, string path, CancellationToken ct, HttpContent? body = null)
    {
        using var req = new HttpRequestMessage(method, path) { Content = body };
        using var response = await Send(req, ct).ConfigureAwait(false);
        if (response.StatusCode != System.Net.HttpStatusCode.NoContent)
            throw new DiskException("服务器未确认操作结果，请刷新后重试。");
    }

    private async Task<T> Call<T>(HttpMethod method, string path, JsonTypeInfo<T> shape,
        CancellationToken ct, HttpContent? body = null, bool anonymous = false)
    {
        using var req = new HttpRequestMessage(method, path) { Content = body };
        using var response = await Send(req, ct, anonymous).ConfigureAwait(false);
        var bytes = await ReadBounded(response.Content, MaxJson, ct).ConfigureAwait(false);
        try
        {
            var value = JsonSerializer.Deserialize(bytes, shape);
            if (value is null || !Valid(value))
                throw new DiskException("服务器返回的数据缺少必要字段，请检查服务地址和版本。");
            return value;
        }
        catch (JsonException ex)
        {
            throw new DiskException("无法解析服务器返回的数据，请确认地址指向 Easy-Netdisk 服务。", 0, ex);
        }
    }

    private static bool Valid(object value) => value switch
    {
        SessionInfo x => !string.IsNullOrWhiteSpace(x.UserId) && !string.IsNullOrWhiteSpace(x.Username)
            && !string.IsNullOrWhiteSpace(x.Token),
        UserInfo x => !string.IsNullOrWhiteSpace(x.UserId) && !string.IsNullOrWhiteSpace(x.Username),
        FileEntry x => !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrWhiteSpace(x.Name) &&
            x.Size >= 0 && (x.IsDir || ValidHash(x.Hash)),
        FilePage x => x.Items != null && x.Items.All(f => f != null && Valid(f)) &&
            x.Total >= x.Items.Count && x.Offset >= 0 && x.Limit > 0,
        BatchResult x => x.Ids is { Length: > 0 } && x.Ids.All(s => !string.IsNullOrEmpty(s)),
        StorageSummary x => x.QuotaBytes > 0 && x.AvailableBytes >= 0,
        Verification x => x.Valid.HasValue && ValidHash(x.Hash) && ValidHash(x.ActualHash),
        UploadResult x => !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrEmpty(x.Name)
            && x.Offset >= 0 && x.Offset <= x.Size,
        UploadResult[] x => x.All(u => u != null && Valid(u)),
        _ => false
    };

    internal static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigit);

    private async Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct, bool anonymous = false)
    {
        if (!anonymous)
        {
            if (string.IsNullOrWhiteSpace(_token) || !AuthenticationHeaderValue.TryParse("Bearer " + _token, out var auth))
                throw new DiskException("登录状态无效，请重新登录。", 401);
            req.Headers.Authorization = auth;
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new DiskException("服务器响应超时，请稍后重试。", 408, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new DiskException("无法连接网盘，请检查网络、服务地址和 HTTPS 证书。", 0, ex);
        }
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            int code = (int)response.StatusCode;
            string? detail = null;
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                try
                {
                    using var doc = JsonDocument.Parse(await ReadBounded(response.Content, 8192, ct).ConfigureAwait(false));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("error", out var error) &&
                        error.ValueKind == JsonValueKind.String)
                        detail = error.GetString();
                }
                catch (Exception ex) when (ex is DiskException or JsonException) { }
            }
            var message = code switch
            {
                400 => "请求参数不正确，请检查输入。",
                401 => anonymous ? "用户名或密码不正确。" : "登录状态已失效，请重新登录。",
                403 => "操作未获授权，请检查邀请码或当前密码。",
                404 => "文件、目录或会话不存在，可能已被移除。",
                409 => "名称冲突或任务状态已改变，请刷新后再试。",
                410 => "服务器上的文件内容已丢失。",
                413 => "请求超过允许的大小。",
                415 => "文件类型不支持预览。",
                422 => "文件校验失败，请检查文件后重试。",
                429 => "请求过多，请稍后再试。",
                507 => "网盘可用空间不足，请清理回收站或未完成的上传。",
                >= 300 and < 400 => "服务地址发生重定向，请直接填写最终 HTTPS 地址。",
                _ => $"网盘服务暂时不可用（HTTP {code}）。"
            };
            if (detail is { Length: > 0 and <= 180 } && detail.Any(c => c >= 0x4e00))
                message = detail;
            throw new DiskException(message, code);
        }
    }

    private static async Task<byte[]> ReadBounded(HttpContent body, int cap, CancellationToken ct)
    {
        if (body.Headers.ContentLength > cap)
            throw new DiskException("返回内容过大，请下载文件后在本机查看。", 413);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            await body.LoadIntoBufferAsync(cap, timeout.Token).ConfigureAwait(false);
            var data = await body.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            if (data.Length == 0) throw new DiskException("服务器返回了空内容，请检查服务地址或稍后重试。");
            return data;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new DiskException("读取服务器响应超时。", 408, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new DiskException("服务器响应过大或连接中断，请稍后再试。", 0, ex);
        }
    }
}
