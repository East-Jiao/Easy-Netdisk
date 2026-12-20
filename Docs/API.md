# Easy-Netdisk HTTP API

所有路径相对于同一 HTTPS 主机。健康检查为 `GET /api/health`。开发环境可读取 `/openapi/v1.json`，原始二进制请求体、Range 和响应头以本文为准。生产环境关闭 OpenAPI。时间使用 UTC Unix 毫秒，大小及偏移按字节计。JSON 属性采用 camelCase。

## 从注册到第一次下载

在 PowerShell 7 中将示例域名换成实际域名。凭据通过交互输入，避免写进终端历史、提交文件或 URL。令牌只存在当前会话。

```powershell
$base = 'https://example.com/api'
$who = Read-Host '用户名'
$secret = Read-Host '密码（至少 12 个字符）' -MaskInput
$invite = Read-Host '邀请码（开放注册可留空）' -MaskInput
$body = @{ username = $who; password = $secret; inviteCode = $invite } | ConvertTo-Json
$session = Invoke-RestMethod "$base/auth/register" -Method Post -ContentType 'application/json' -Body $body
$headers = @{ Authorization = "Bearer $($session.token)" }
Remove-Variable secret,invite,body
Invoke-RestMethod "$base/storage" -Headers $headers
$item = Invoke-RestMethod "$base/files?name=readme-copy.md" -Method Put -Headers $headers -InFile ./README.md -ContentType 'application/octet-stream'
Invoke-WebRequest "$base/files/$($item.id)/download" -Headers $headers -OutFile ./readme-copy.md
(Get-FileHash ./readme-copy.md).Hash -eq $item.hash
Invoke-RestMethod "$base/auth/logout" -Headers $headers -Method Post
Remove-Variable session,headers
```

已有账号再次使用时将 register 换成 login，省略邀请码。注销会吊销当前令牌。请将客户端长期令牌放入系统安全存储。

| 功能 | 说明 |
|---|---|
| [注册、登录与撤销](Identity.md) | 用户名、口令、邀请码、令牌上限及限流 |
| [目录与空间](Catalog.md) | 文件列表、搜索、新建目录、移动、复制、重命名、回收与恢复 |
| [上传与队列](Transfers.md) | 原始流、顺序分片、同账号秒传、暂停、恢复和取消 |
| [空间回收](StorageCleanup.md) | 临时文件和无引用实体的清理时机 |

## 下载、预览与校验

均要求 `Authorization: Bearer <token>`。文件 ID 来自上传响应或列表。指定 `?transferId=mytask1` 可以在请求开始前确定任务标识。并行请求必须使用不同任务标识。

| 请求 | 结果 |
|---|---|
| GET 或 HEAD /api/files/{id}/download | 附件流或仅响应头。支持 Content-Length、Accept-Ranges、ETag、X-Content-Sha256 和 X-Transfer-Id |
| GET 或 HEAD /api/files/{id}/preview | 文件头识别为 PNG、JPEG、GIF 或 WebP 时按原始尺寸内联，其他类型返回 415。无缩略图转码 |
| POST /api/files/{id}/verify | 从服务器磁盘重读后返回 valid、入库 hash 和本次 actualHash。大文件操作会使用一个传输槽 |

1. 向下载地址发送 HEAD，保存包含双引号的 ETag 以及总长度。下载分片时，每个 GET 使用单个区间，例如 `Range: bytes=0-1048575`。两端都包含在内。最后一段可用开放尾端，后缀范围如 `bytes=-1024`。区间无效、多段或越界返回 416。
2. 暂停时对任务发送 POST /api/transfers/{transferId}/pause，中断流后保存实际写入的字节数。服务端进度表示已交给网络的字节位置，网络缓冲可能尚未送达。
3. 恢复时 POST /api/transfers/{transferId}/resume，然后重新 GET，附上 `Range: bytes=已落盘长度-` 和 `If-Range: 原ETag`。重启后任务历史可能已消失，直接用 Range 新建请求。只有收到 206 且 Content-Range 起点正确才能追加。返回 200 时须重新写整个文件。全部写完后对比本地 SHA-256。
4. 未登录返回 401，不能访问的文件和已回收文件返回 404。校验失败时不要用损坏的数据覆盖本地副本。
