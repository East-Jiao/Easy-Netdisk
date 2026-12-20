# Easy-Netdisk 服务端自学路线

从「看得懂基本语法」出发，最后在空项目里，按同一套接口约定独立做出一个能注册、存文件、断线续传、恢复误删并能部署的网盘。

这份清单记录**你的学习进度**，项目功能进度见 [todo.md](../todo.md)。在 Obsidian 中打开仓库目录，完成一个小实验就勾一项。章节里的缩进表示源码位置，同一个文件可能从几个角度读。

## 怎么安排一天

每天 60 分钟。前 10 分钟关掉源码，复述昨天的请求经过哪些方法。接着 15 分钟用断点追一个新方法，25 分钟在练习项目里重写其中一小段，最后 10 分钟跑一条正常用例和一条失败用例。记下「输入、原先猜测、实际结果、原因」。查类库文档和用 IDE 补全都可以。

按每周 7 小时估算，4 周约 28 小时能跟着调试器读请求，12–14 周约 84–98 小时做出基础版。把分片、并发、部署和故障恢复也独立做一遍，预留 **24–32 周，约 168–224 小时**。以下 24 周是第一轮，剩下 8 周可用来补基础、重做没通过的实验。每周第 7 天只复测或补缺。

| 时间 | 本阶段应交付的作品 |
| --- | --- |
| 第 1–4 周 | 在本机跑通健康检查，自己写一个有输入校验的 API |
| 第 5–8 周 | 登录后才能访问、重启不丢数据的小型文件目录 |
| 第 9–14 周 | 能管理文件夹、上传和下载的基础网盘 |
| 第 15–20 周 | 可恢复的分片传输、并发上限、进度与校验 |
| 第 21–24 周 | 一次可回滚部署、一份恢复记录、独立完成的回归测试 |

## 源码树 · 按章号找文件

```text
Easy-Netdisk/
├── EasyNetdisk.slnx                           ① 解决方案
├── EasyNetdisk.Server/
│   ├── EasyNetdisk.Server.csproj              ① 编译与依赖
│   ├── Properties/launchSettings.json         ① 本机调试
│   ├── EasyNetdisk.Server.http                ① 请求样例
│   ├── Program.cs                             ② 服务入口
│   ├── Store.cs                               ③ 连接、表与数据目录
│   ├── Controllers/
│   │   ├── AuthController.cs                 ④ 账户
│   │   ├── CatalogController.cs              ②⑤ 目录与文件
│   │   ├── StreamUploadController.cs         ⑥ 普通上传
│   │   ├── DownloadController.cs             ⑥⑦ 下载
│   │   ├── Media.cs                          ⑥ 预览与校验
│   │   ├── UploadsController.cs              ⑦ 分片上传
│   │   └── TransfersController.cs            ⑧ 任务进度
│   ├── Identity/
│   │   ├── AccountService.cs                 ④ 密码与会话
│   │   └── DiskIdentity.cs                   ④ 鉴权与限流
│   ├── Catalog/
│   │   ├── Catalog.cs                        ①③⑤ 记录、查询与事务
│   │   ├── Changes.cs                        ⑤ 文件夹与重命名
│   │   ├── Batch.cs                          ⑤ 批量操作
│   │   ├── Trash.cs                          ⑤ 回收站
│   │   └── Storage.cs                        ①⑤ 用量
│   ├── Transfers/
│   │   ├── UploadStore.cs                    ⑥⑦ 上传会话
│   │   ├── UploadStream.cs                   ⑥⑦ 文件流
│   │   └── TransferQueue.cs                  ⑧ 排队与取消
│   └── StorageCleanup.cs                     ⑧ 后台清理
├── tests/                                    ⑨ 接口回归
└── deploy/                                   ⑨ Linux 发布与 HTTPS
```

> [!tip] 练习环境
> 参考项目只负责阅读和调试。另建一个练习解决方案，把接口当题目，把 tests 当验收工具。只在隔离的测试目录运行删除、清空、破坏文件和断电恢复实验。不要使用云端真实用户的数据、令牌或私钥。

## 第 1 章 · 第 1–2 周，先认识项目与 C# 的数据模型

- [ ] [EasyNetdisk.slnx](../EasyNetdisk.slnx) — 在 Visual Studio 打开解决方案，找到启动项目。区分解决方案、项目、命名空间和程序集。
  - [ ] [EasyNetdisk.Server.csproj](EasyNetdisk.Server.csproj) — 找到 Web SDK、目标框架、Nullable 和包引用。分清 `dotnet restore`、`build`、`run`、`publish` 分别做什么。
  - [ ] [Properties/launchSettings.json](Properties/launchSettings.json) — 比较 http 和 https 两个启动配置。记下端口、Development 环境和实际监听地址。
  - [ ] [EasyNetdisk.Server.http](EasyNetdisk.Server.http) — 选 https 配置启动，用 VS 发送健康检查。也可以用下方的回环 HTTP 练习。
  - [ ] [Catalog/Catalog.cs](Catalog/Catalog.cs) → `FileEntry` — 写一个记录类型，包含名称、`long` 字节数、`string?` 父目录。用 `with` 创建同内容不同名称的副本。试算 5 GiB，用 `5L * 1024 * 1024 * 1024` 观察为何不能只用 int。
  - [ ] [Catalog/Storage.cs](Catalog/Storage.cs) → `StorageSummary` — 在控制台用 `List<T>` 保存三条记录，通过 `Where`、`Sum`、`OrderBy` 统计活跃文件。写一个只读计算属性，给总大小加上回收站大小。

从仓库根目录打开 PowerShell，在当前窗口为练习指定单独的数据目录。服务进程只监听本机。

```powershell
$env:Disk__Root = Join-Path $env:TEMP ("easy-practice-" + [guid]::NewGuid().ToString("N"))
dotnet run --project EasyNetdisk.Server --launch-profile http
```

服务运行时在另一个窗口执行，结束后回原窗口按 Ctrl+C。需要重启续传实验时保留原窗口的环境变量。

```powershell
Invoke-RestMethod http://localhost:5239/api/health
```

- [ ] **验收**：返回值中能看到 `status` 为 `ok`。在 VS 的 `Program.Main` 和健康检查处理代码处分别停一次，指出哪一处在启动时执行、哪一处每次请求都执行。

## 第 2 章 · 第 3–4 周，跟着一次 HTTP 请求走

- [ ] [Program.cs](Program.cs)
  - [ ] 画出客户端 → DNS 解析 → TCP 连接 → TLS 验证证书 → HTTP 请求 → Nginx → Kestrel 的路径。标出本机 HTTP 实验省略了哪些步骤，区分服务器公网端口和进程监听端口。
  - [ ] 沿着 `WebApplication.CreateBuilder`、`AddControllers`、`Build`、`MapControllers`、`Run` 顺序读。解释控制器构造函数中的 `Store` 从哪里来。比较 Singleton、Scoped 和 Transient 依赖生命周期。
  - [ ] 在 `await next()` 前后各设断点。先请求 `/api/health`，再匿名请求 `/api/files`，比较路由、限流、身份认证、授权各在哪一步执行。
  - [ ] 找到 `ApiError` 到 HTTP 状态码的对应关系。理解 `try/catch/finally`、类型模式匹配、`Response.HasStarted`、`TraceIdentifier`。
- [ ] [Controllers/CatalogController.cs](Controllers/CatalogController.cs)
  - [ ] 对比 `[HttpGet("files/{id}")]`、`[FromQuery]` 和 JSON 请求体。写出路径参数、查询参数、请求头和正文分别适合传什么。能说清 PUT、POST、PATCH、DELETE 的用途。
  - [ ] 用练习项目写 `GET /api/size?bytes=1024`，返回 JSON 对象，字节数小于零时返回 400。用 `System.Net.Http.HttpClient` 和 `System.Net.Http.Json` 发请求、读结果。

- [ ] **验收**：解释 200、201、204、400、401、403、404、409、500 的差别。在一个新控制器中独立完成上面的接口，让无参数、负数、零和 5 GiB 四组输入都符合自己的接口约定。

## 第 3 章 · 第 5–6 周，文件名、实体和数据库索引

- [ ] [Store.cs](Store.cs)
  - [ ] `Store` 构造函数 — 跟踪 `IConfiguration` 从 appsettings 和环境变量取值。用 `Directory`、`Path.Combine`、`Path.GetFullPath` 找到测试目录下的 `disk.db`、`blobs` 和 `tmp`。
  - [ ] `ValidName`、`SafeKey` — 解释为什么显示名称和服务器实体路径分开。用中文名、空白名、`../demo`、`a/b`、超长 UTF-8 文件名测试。
  - [ ] `Schema` — 画出 users、tokens、nodes 和 uploads 四张表的关联。用一行文件、一行文件夹说明 `parent_id`、`is_dir`、`hash` 和 NULL。找出同一目录下禁止活跃文件重名的唯一索引。
  - [ ] `Open`、`Sql.Cmd` — 学会 `Microsoft.Data.Sqlite` 的连接、参数、命令、读取器和 `using`。用占位参数插入带单引号的名字。分别用 `ExecuteScalar`、`ExecuteReader`、`ExecuteNonQuery` 统计、查询、修改。
- [ ] [Catalog/Catalog.cs](Catalog/Catalog.cs) → `Run<T>` — 理解 `Func<Catalog,T>` 和 lambda 如何把多条 SQL 包在一个事务中。给第二条写入制造重名冲突，观察第一条是否回滚。了解 WAL 和 SQLite 同一时间只有一个写入者的限制。

- [ ] **验收**：独立写出「按用户列根目录」的参数化查询。插入两位用户的同名文件，重启后各自只查到一条；同一用户同目录重复插入失败。

## 第 4 章 · 第 7–8 周，账户、会话与权限

- [ ] [Controllers/AuthController.cs](Controllers/AuthController.cs)
  - [ ] 注册、登录 → 从 JSON 记录类型跟到 `SessionInfo`。找出 `[AllowAnonymous]`、请求体限制、选配邀请码与不缓存响应的声明。
  - [ ] 登出、全部登出、修改密码 → 说明只删除客户端保存的令牌会留下什么风险。
- [ ] [Identity/AccountService.cs](Identity/AccountService.cs)
  - [ ] `Register`、`Login` — 用框架的 `IPasswordHasher<string>` 生成并验证带盐口令摘要。给相同密码生成两次摘要并验证，解释为什么不用文件 SHA-256 代替密码哈希。
  - [ ] `IssueToken`、`Revoke` — 找到随机令牌的生成和摘要入库位置，理解没有固定到期时间、可主动撤销和会话数量上限三者的关系。
- [ ] [Identity/DiskIdentity.cs](Identity/DiskIdentity.cs)
  - [ ] `AddDiskIdentity` — 读按来源 IP 的限流策略；遇到 429 时查看 `Retry-After`。对照 `Program.cs` 判断反向代理应如何传递来源地址。
  - [ ] `DiskTokenHandler` → `ClaimsPrincipal` → `ApiController.UserId` — 沿 Bearer 请求头追到数据库和当前用户 ID。理解文件操作为何必须从已验证身份取用户 ID。
- [ ] **验收**：用两个独立会话登录同一账号，注销一枚后另一枚仍能访问。改密后全部旧令牌失效。再注册另一账号，已知之前的文件 ID 仍读不到原账号的文件。参考 [账户接口](../Docs/Identity.md)。

## 第 5 章 · 第 9–10 周，目录树、搜索与回收站

- [ ] [Controllers/CatalogController.cs](Controllers/CatalogController.cs) → `Read`、`Write` — 看 `partial class Catalog` 如何把同一个类拆成数个文件。
  - [ ] [Catalog/Catalog.cs](Catalog/Catalog.cs) → `List`、`Page`、`Search` — 分辨单层列表和递归搜索。练习 LIMIT、OFFSET、排序、`WITH RECURSIVE`，搜索含 `%` 的字面文件名。
  - [ ] [Catalog/Changes.cs](Catalog/Changes.cs) → `NewFolder`、`Rename` — 在根目录建 A，下面再建 B，改名后用节点 ID 查询，确认子目录关联未丢失。
  - [ ] [Catalog/Batch.cs](Catalog/Batch.cs) → `CheckSelection`、`Copy` — 用 `Dictionary` 给新目录树记录新旧 ID 映射。尝试把 A 移入 B，说明循环会破坏什么。让批量操作中有一项重名，检查其他项是否被回滚。
  - [ ] [Catalog/Trash.cs](Catalog/Trash.cs) → `Recycle`、`Restore`、`Purge` — 先删除 B，再删除 A。只恢复 A 时，B 应仍留在原来的回收组。说出何时可以移除共享实体。
  - [ ] [Catalog/Storage.cs](Catalog/Storage.cs) — 分清当前用户占用、全局可用额度和磁盘实际剩余空间。两个引用共享一个 10 MiB 实体，逻辑占用仍为 20 MiB。把其中一个放入回收站，再彻底删除，逐步核算总量。
- [ ] **验收**：独立重建上述 A/B 目录实验，能从 [目录接口](../Docs/Catalog.md) 的请求追到 SQL，并加一条「父目录已删除时恢复子项」回归测试。

## 第 6 章 · 第 11–14 周，先完成普通上传和下载

准备文件 `abc.txt`，仅包含三个 ASCII 字节 `abc`，没有换行或 BOM。后面每次测试先手算结果，再看程序。另准备一份较大的测试文件对比内存曲线。

- [ ] [Controllers/StreamUploadController.cs](Controllers/StreamUploadController.cs) → `Put`
  - [ ] 用 `HttpClient` 和 `StreamContent` 将原始文件字节发给 `PUT /api/files?name=abc.txt`。解释文件名为什么要 URL 编码，`Content-Length` 如何决定预留空间。区分原始字节和 multipart 表单。
  - [ ] [Transfers/UploadStore.cs](Transfers/UploadStore.cs) → `Start`、`CheckDestination`、`CheckQuota`、`Promote` — 对照数据库和磁盘，记录临时文件、上传记录、正式节点、内容实体逐个出现的时间。解释为何不能让数据库写锁等待网络。
  - [ ] [Transfers/UploadStream.cs](Transfers/UploadStream.cs) → `Append` — 用 `FileStream`、`ReadAsync`、`WriteAsync` 实现 64 KiB 分块复制。观察 `ReadAsync` 实际返回值。在 `finally` 归还 `ArrayPool<byte>` 缓冲区，用 `await using` 关闭流。
  - [ ] 给练习方法加 `CancellationToken` 和 `Task<T>`，把客户端断开的信号传给读写操作。一次普通上传中断，应释放临时文件和预留空间。
- [ ] [Controllers/DownloadController.cs](Controllers/DownloadController.cs) → `Find`、`Open`、`Send`
  - [ ] 用已验证用户的节点查实体，记录返回文件名、字节长度和 SHA-256。比较 GET 与 HEAD 的响应正文。用 `HttpCompletionOption.ResponseHeadersRead` 在练习客户端边接收边写入文件。
  - [ ] [Controllers/Media.cs](Controllers/Media.cs) → `DetectImage`、`Verify` — 识别文件头和文件扩展名的差别。用普通文本改名为 .png，确认预览返回 415；用真实 PNG 确认 inline 预览。用 `SHA256.HashDataAsync` 重算下载结果并比对。

- [ ] **基础版验收**：在练习项目独立完成注册 → 登录 → 新建目录 → 上传 → 按名称找回 → 下载 → 比对字节 → 删除 → 恢复。再试 0 字节、中文名字、大文件和取消操作。观察 VS 诊断工具，文件增大时，内存不能跟着整个文件大小等比例上涨。

## 第 7 章 · 第 15–17 周，断线后从哪里继续

- [ ] [Controllers/UploadsController.cs](Controllers/UploadsController.cs)
  - [ ] `Start`、`Append`、`Finish` — 参照 [分片接口](../Docs/Transfers.md) 将 `abc` 拆成 `ab` 和 `c`。注意会话 ID 和最终文件 ID 的区别。理解按序写入、片段上限、空文件直接完成的处理。
  - [ ] [Transfers/UploadStore.cs](Transfers/UploadStore.cs) → `Advance` — 解释条件更新 `WHERE ... offset=$prev AND paused=0` 如何拒绝旧请求。模拟第一片成功但响应丢失，重新查询偏移量再发送。
  - [ ] [Transfers/UploadStream.cs](Transfers/UploadStream.cs) → `IncrementalHash` 与 `Digest` — 分片摘要和整文件摘要分别检验什么？给第二片发送错误摘要，确认返回 422，持久化偏移量仍是 2。
  - [ ] 秒传 — 在文件已存在后，用同一账号、不同文件名和相同大小、哈希创建新会话，检查是否直接得到 `instant:true`。换个空账号重复操作，必须要求上传数据。
- [ ] [Controllers/DownloadController.cs](Controllers/DownloadController.cs) → `Resolve`、`Send`
  - [ ] 读 `Range`、`Content-Range`、`ETag`、`If-Range`。每条请求只取一段，含两端的区间长度等于 `end - start + 1`。多个独立请求可分段并行，按位置写回再校验整文件。
  - [ ] 为练习客户端保存本地已落盘长度和 ETag。断线后新请求按本地长度续传。若收到完整的 200，覆盖临时文件再写，避免把新旧内容拼在一起。

| 对 3 字节文件的实验 | 应当观察到 |
| --- | --- |
| 上传 ab 后重启测试服务 | 用同一数据目录查到 offset 为 2 |
| 重发 offset 为 0 的片段 | 409，查询后从第 2 字节偏移处发 c |
| 下载 `Range: bytes=0-1` | 206，正文 ab，Content-Range 为 `bytes 0-1/3` |
| 下载 `Range: bytes=2-` | 206，正文 c |
| 下载 `Range: bytes=3-` | 416，Content-Range 为 `bytes */3` |
| 带不匹配的 If-Range 请求后半段 | 200，正文 abc |

- [ ] **验收**：能分别解释上传和下载时，哪一端持有可信的续传位置。重启后完成分片上传，断线后完成下载，最终哈希与源文件一致。

## 第 8 章 · 第 18–20 周，传输队列、进度与清理

- [ ] [Transfers/TransferQueue.cs](Transfers/TransferQueue.cs)
  - [ ] `AcquireAsync`、`Schedule` — 画出字典键 `(User, Id)` 和先进先出的 `LinkedList`。用 `TaskCompletionSource` 表达「等到空位再继续」。解释等待和占有槽位的区别。
  - [ ] `Lease.Report`、`Release` — 对比 `lock` 和 `Interlocked` 的作用范围。在纸上列出成功、异常、等待时取消三条路径，检查占用的槽位是否都只释放一次。
  - [ ] `Stop`、`Resume` — 用关联的 `CancellationTokenSource` 同时响应用户暂停和断网。理解为何在锁外触发取消，为什么不能在 `lock` 块中等待异步 I/O。
- [ ] [Controllers/TransfersController.cs](Controllers/TransfersController.cs)
  - [ ] 发送较大文件时每秒查询任务，记录 `state`、`offset`、`total` 和 `position`。计算进度时处理 total 等于零的情况。区分进程内进度、SQLite 已提交偏移和客户端已写入磁盘的长度。
  - [ ] 暂停下载后调用 resume，再让客户端发起新的 Range 请求。重启服务，比较已消失的临时队列状态和仍可恢复的上传会话。
- [ ] [StorageCleanup.cs](StorageCleanup.cs) — 跟踪后台任务的启动、停止、超时判断与删除前复查。画出三类对象的保留条件：正在传输的临时文件、仍在回收站中的文件、已无任何节点引用的内容实体。

- [ ] **验收**：在本地练习环境将 `Transfers__Concurrency` 设为 1、`Transfers__Backlog` 设为 1。让第一个慢请求占满槽位，观察第二个排队、第三个收到 429。取消第一个，第二个应开始执行。删除一个副本并运行清理，另一个共享相同实体的文件仍能正常下载。

## 第 9 章 · 第 21–24 周，发布、回归与独立复刻

- [ ] [tests/](../tests/)
  - [ ] [run.py](../tests/run.py) — 从仓库根目录先运行下方两条命令。脚本启动独立的本机服务和临时数据库。读懂每组测试怎样准备输入、发送请求和断言结果。Python 只用来驱动 HTTP 测试，也可以在练习项目用 C# 重写一例。
  - [ ] [identity.py](../tests/identity.py)、[catalog.py](../tests/catalog.py)、[transfers.py](../tests/transfers.py) — 每组挑一条失败路径，按「准备 → 操作 → 验证」写出预期。给练习项目加一个能先失败再通过的测试，用 Git 分支和独立提交记录修复。
- [ ] [deploy/](../deploy/)
  - [ ] [easynetdisk.service](../deploy/easynetdisk.service) — 区分本地调试、Release 构建和 Linux 自包含发布。核实目标 CPU 架构、可执行权限和系统依赖。找到服务账号、回环地址、私有数据目录、环境变量文件和内存限制。
  - [ ] [nginx.conf](../deploy/nginx.conf) — 从 443 跟踪到 Kestrel 端口。写下证书域名、证书链、私钥权限及续期检查步骤，区分请求与响应缓冲。用 `nginx -t`、`systemctl status`、`journalctl` 排查配置、进程和日志。
  - [ ] 部署演练 — 在可丢弃的 Linux 环境验证健康检查、401 和带令牌下载。记录峰值内存、磁盘余量、总出流量与下载耗时。比较 Mbps 和 MB/s，区分带宽上限与服务端并发数。
  - [ ] 恢复演练 — 在测试环境暂停写入、停止服务，把整个数据目录做一致性备份。恢复到新目录后启动实例，验证用户、目录、文件 SHA-256 和待续传任务。模拟新版本启动失败，切回兼容的上一版本并记录耗时。

```powershell
dotnet build EasyNetdisk.slnx -c Release
python tests/run.py
```

## 最终自测 · 从空目录开始

- [ ] 只看接口说明，画出请求链路和四张表，列出每条操作的授权条件、出错响应和恢复方法。
- [ ] 独立实现第二个可运行的服务端。能查标准库、看官方示例，遇到错误能读调用栈、打断点和写复现测试。
- [ ] 用两个账户验证隔离，模拟重复请求、分片断线、空间不足、服务重启、共享实体被部分删除和恢复冲突。每项都能展示数据没有串户、丢失或重复写入。
- [ ] 从干净环境部署一次，确认 TLS 有效、未授权请求被拒绝、备份可恢复。把操作步骤交给一天后的自己照着重复，补全所有靠记忆才能做的步骤。

如果最后卡住，每次只回到对应的一章。比如下载拼接后哈希不同，就回第 7 章先重现三字节实验，再查 Range、ETag 和本地文件长度。
