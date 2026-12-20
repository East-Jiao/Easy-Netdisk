# 文件上传和传输队列

所有路径都用当前用户的 `Authorization: Bearer <token>`。客户端请使用 HTTPS。上传的二进制请求使用 `Content-Type: application/octet-stream`、准确的 `Content-Length` 和原始文件字节。不要套 multipart 表单。文件名位于查询参数时须进行 URL 编码。

## 单次流式上传

```bash
curl -fS -X PUT "$BASE/api/files?name=notes.txt&transferId=job1" \
  -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/octet-stream' \
  --upload-file notes.txt
```

可传 `parentId` 指定目录，省略表示根目录。可在请求头中带 `X-Content-Sha256`（64 位十六进制）。服务端以 64 KiB 缓冲区流式写入临时文件，同步计算 SHA-256。成功后响应文件信息，例如：

```json
{"id":"f1","parentId":null,"name":"notes.txt","size":3,"hash":"ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad","created":1780000000000,"updated":1780000000000,"isDir":false,"instant":false}
```

`transferId` 可由客户端提前指定，限 1–64 个字母、数字、下划线或短横线，建议使用随机 UUID。不传时由服务端生成，并在响应头 `X-Transfer-Id` 返回。同一用户不能同时使用相同的任务 ID。单次上传中断时清理临时文件和配额，重试须从头发送。大文件和不稳定网络宜选分片接口。

## 分片上传、续传和秒传

1. `POST /api/uploads` 使用 JSON 请求体 `{"name":"video.mp4","size":123456,"parentId":null,"hash":null}`。必须给出文件名和精确的总字节数。已知完整文件的 SHA-256 时填写 `hash`。若本人已有相同大小、哈希的正常文件且实体存在，立即返回文件信息和 `instant:true`，无需传输。仅知道其他账号的哈希不能进行秒传。
2. 普通响应含 `instant:false`、会话 `id`、`offset`、`size`、`name`、`parentId`、`hash`、`updated`、`paused`。此时 id 表示上传会话，也是任务 ID。每次 `PUT /api/uploads/{id}?offset=0` 发送 1 字节至 16 MiB 的连续片段。可选头 `X-Chunk-Sha256` 校验本片，成功后响应中的 `offset` 指向下一片的起点。同一个文件按顺序发送，多个文件可以同时排队。
3. `GET /api/uploads` 列出本人未完成的分片会话，`GET /api/uploads/{id}` 查看单个会话。重连或收到 409 时，以这里的 `offset` 定位源文件。未完整接收、校验失败或暂停中的片段需整片重发。服务重启后可继续未过期的会话。确保本地文件未变，建议总是提供完整哈希。
4. 当 `offset == size` 时调用 `POST /api/uploads/{id}/complete`。空文件直接执行此步。可以额外传入 `X-Content-Sha256`，整文件校验成功后临时文件转为实体，返回正式文件信息和新的文件 ID。最终响应如果因网络丢失，请先在目标目录按名称和哈希核对结果。初始化时指定了错误的总哈希或源文件内容已改变，须取消并重建任务。
5. `DELETE /api/uploads/{id}` 放弃该会话，释放预留空间，成功返回 204。已完成文件请用文件管理接口。

示例将 `abc` 拆为两片。需把下例的 `ID` 设置成第一步返回的会话 ID，`BASE` 为不带末尾斜杠的站点地址。

```bash
AUTH="Authorization: Bearer $TOKEN"
BIN='Content-Type: application/octet-stream'
curl -fS "$BASE/api/uploads" -H "$AUTH" -H 'Content-Type: application/json' \
  -d '{"name":"abc.txt","size":3}'
curl -fS -X PUT "$BASE/api/uploads/$ID?offset=0" -H "$AUTH" -H "$BIN" --data-binary 'ab'
curl -fS -X PUT "$BASE/api/uploads/$ID?offset=2" -H "$AUTH" -H "$BIN" --data-binary 'c'
curl -fS -X POST "$BASE/api/uploads/$ID/complete" -H "$AUTH" \
  -H 'X-Content-Sha256: ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad'
```

## 传输队列

上传、下载和文件合并前的校验共用进程内先进先出队列。默认同时执行 3 个请求，另有 24 个等待位，可通过 `Transfers__Concurrency` 和 `Transfers__Backlog` 调整。服务端不给单个文件设置固定速率。当前设计按单进程部署。HTTP 请求等待期间保持连接，客户端及反向代理的超时要覆盖排队时间。Nginx 建议关闭请求和响应缓冲。

| 请求 | 行为 |
| --- | --- |
| GET /api/transfers | 当前用户的排队、活动和近期任务，以及待续传的分片会话 |
| GET /api/transfers/{id} | 返回单个任务，建议客户端间隔 1 秒查询 |
| POST /api/transfers/{id}/pause | 停止等待或中断当前传输。分片会话会持久化暂停状态 |
| POST /api/transfers/{id}/resume | 解除暂停。客户端还需发起新的 HTTP 请求以继续传输 |
| DELETE /api/transfers/{id} | 取消本次任务，同时删除关联的未完成分片会话，成功返回 204。不会删除已完成的文件 |

`direction` 为 upload、download 或 verify。排队时 `position` 从 1 开始，其他情况为 0。`offset` 为绝对字节位置，`total` 为文件总长，`updated` 为 Unix 毫秒。传输状态包括 queued、running、paused、ready、staged（所有片段已写入，等待 complete）、partial、completed、interrupted、canceled。完成一个 Range 请求不意味着已取得其前面的内容。下载端务必按本地已持久化长度发起后续 Range 请求。

进程内仅保留最近约 512 条任务记录，重启后仅未完成的分片会话能从数据库恢复。传输中的 `offset` 用于界面反馈，暂停时可能发生短暂回退。接收端暂停读取或连接断开时以落盘进度为准。单次上传和下载被中断时，调用方可能收到连接关闭提示。

## 错误与容量

| 状态码 | 调用方处理 |
| --- | --- |
| 400 / 411 / 413 | 检查名称、参数、Content-Length 和分片大小 |
| 404 | 检查目录或会话是否仍存在且属于当前用户 |
| 409 | 检查同名冲突、活动任务、暂停状态以及最新偏移量 |
| 422 | 哈希校验失败，检查本地源文件和当前分片 |
| 429 | 队列或预留会话过多，稍后重试并清理闲置会话 |
| 507 | 逻辑配额或物理空间不足，清理回收站与闲置会话 |

磁盘配额按逻辑文件总大小加上所有已预留的上传大小计算。回收站和秒传得到的文件同样占用逻辑配额。未完成会话最多同时保留 128 个。物理文件按 SHA-256 去重。
