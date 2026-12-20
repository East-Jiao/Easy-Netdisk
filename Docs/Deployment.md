# Linux 部署与维护

服务端使用 .NET 10 和 SQLite。下列示例针对 Ubuntu 22.04 x86-64、2 核、2 GiB 内存、50 GiB 系统盘。运行时随包发布。Linux 仍需系统原生库（glibc、OpenSSL、ICU、zlib 等），以及 Nginx、systemd、curl、tar、openssl。ARM64 需另发 linux-arm64 包。

## 本机开发与测试

在仓库根目录使用 .NET 10 或可面向 net10.0 的 .NET 11 SDK，黑盒测试使用 Python 3.10 以上标准库。

```powershell
dotnet build EasyNetdisk.slnx -c Release
python tests/run.py
python tests/cleanup.py EasyNetdisk.Server/bin/Release/net10.0/EasyNetdisk.Server.dll
dotnet run --project EasyNetdisk.Server --launch-profile https
```

测试使用临时库与独立端口。其他脚本单独运行时也请用隔离的测试服务。开发端口 https://localhost:7121，OpenAPI 定义位于 /openapi/v1.json。开发默认存储在程序输出下的 data，清理构建目录前请先备份需要保留的内容。要固定位置可预设 Disk__Root 为专用目录。

## 发布与安装

```powershell
dotnet publish EasyNetdisk.Server -c Release -r linux-x64 --self-contained true -o work/release -p:DebugType=None
tar -czf work/server.tar.gz -C work/release .
Get-FileHash work/server.tar.gz
```

将压缩包、[安装脚本](../deploy/install.sh)、[服务单元](../deploy/easynetdisk.service) 及 [Nginx 模板](../deploy/nginx.conf) 用 SSH 上传至仅管理员可读的暂存目录。重新发布前使用空输出目录，勿将真实配置、私钥或用户数据打入包。每个版本用新的发布编号。

```bash
sha256sum server.tar.gz  # 与构建机比对后再继续
sudo bash install.sh server.tar.gz r001
sudo systemctl status easynetdisk
curl -fsS http://127.0.0.1:5218/api/health
```

脚本创建专用账号，首次生成 root 私有的 /etc/easynetdisk/server.env，之后保留。使用本机受信终端读取其中 Identity__InviteCode。注册需附加 inviteCode。更换邀请码并重启可关闭旧邀请，留空允许公众注册。服务支持无固定到期时间的令牌，丢失时请用其他设备登录并执行全部退出。

将完整证书链和私钥装到 /etc/nginx/ssl/easynetdisk/fullchain.pem 和 private.key，目录 0700，私钥 0600。把模板中的 example.com 和 www.example.com 换成证书覆盖的实际域名，备份旧站点配置，检查同名虚拟主机冲突，再安装到 /etc/nginx/conf.d/ 下以 .conf 结尾的文件。80 端口仅跳转，客户端应始终从 HTTPS 开始。根路径预留给个人主页。

```bash
sudo nginx -t && sudo systemctl reload nginx
curl -fsS https://example.com/api/health
curl -s -o /dev/null -w '%{http_code}' https://example.com/api/files  # 应为 401
sudo journalctl -u easynetdisk -n 50 --no-pager
```

只让本机反向代理接入 5218。更换证书时检查完整链、域名、有效期及密钥匹配，测试配置再重载，并从外部检查 443 返回的新证书。未配置自动续期。自包含包升级安全补丁需要用已更新的 SDK 和依赖重新发布。

## 容量、备份和回滚

- /opt/EasyNetdisk/current 指向 releases 下的版本。/var/lib/easynetdisk 为私有数据目录，包含 disk.db 及可能的 WAL、blobs、tmp。不要把此目录作为 Nginx 静态文件目录。
- systemd 模板设置全局逻辑配额 24 GiB，物理余量 5 GiB。同时运行 3 个传输任务，最多 24 个排队。单元的内存软限制 512 MiB、硬限制 768 MiB。服务不设置每秒字节上限。按实际磁盘和套餐流量调整。配额增加时同步检查 Nginx 的 client_max_body_size。
- [回收说明](StorageCleanup.md) 涵盖未完成上传和回收站。常规删除进回收站，彻底删除无法通过 API 撤销。物理回收延迟不代表可恢复。
- 先停止写入并执行 sudo systemctl stop easynetdisk，将整个私有数据目录、环境文件、部署单元及反代配置备份到单独的受控介质，完成后启动。备份包含凭证信息，请加密保存。定期在隔离目录验证恢复、登录、下载摘要和待续传偏移。当前版本没有异地自动备份。
- 新版本启动或健康检查失败时，安装脚本尝试恢复原版本链接和单元。手工回退先停服务，确认旧版能够读取当前数据库，再切回旧版目录或恢复与其匹配的数据备份，随后启动并验证健康检查。禁止两套程序同时写同一数据目录。
