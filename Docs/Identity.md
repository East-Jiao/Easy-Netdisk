# 账户与会话

接口前缀为 `/api/auth`。注册和登录接受 JSON，成功返回 HTTP 200 和以下字段。示例值只说明结构。

```json
{
  "userId": "45f23c3d25d242b19eff0b034aa46a77",
  "username": "disk_user",
  "token": "<new-token>"
}
```

| 请求 | JSON 请求体 | 成功结果 |
| --- | --- | --- |
| POST /register | `username`、`password`、可选的 `inviteCode` | 创建账户并签发会话 |
| POST /login | `username`、`password` | 签发独立会话 |
| GET /me | 无 | 返回 `userId` 和 `username` |
| POST /logout | 无 | 204，注销当前会话 |
| POST /logout-all | 无 | 204，注销当前账户的所有会话 |
| POST /password | `currentPassword`、`newPassword` | 204，改密后撤销全部会话，需重新登录 |

除注册和登录外，请求均需携带 `Authorization: Bearer <token>`。请使用 HTTPS，仅在开发机回环地址使用 HTTP。不要把令牌放进 URL、日志、Git 或共享截图。MAUI 客户端可以把令牌放在 SecureStorage 中。

## 调用示例

以下 Python 代码在终端读取密码，使用本地测试地址登录、获取当前用户信息、注销。先用同一格式调用 register 接口完成注册。

```python
import getpass, json
from urllib.request import Request, urlopen

base = "http://127.0.0.1:5239/api/auth/"
data = json.dumps({"username": input("用户名 "), "password": getpass.getpass()}).encode()
login = Request(base + "login", data, {"Content-Type": "application/json"})
with urlopen(login, timeout=10) as response:
    token = json.load(response)["token"]

headers = {"Authorization": f"Bearer {token}"}
with urlopen(Request(base + "me", headers=headers), timeout=10) as response:
    print(json.load(response))

with urlopen(Request(base + "logout", headers=headers, method="POST"), timeout=10) as response:
    print(response.status)
```

## 使用约束

- 用户名去除首尾空白后长 3 到 64 位。允许英文字母、数字、常用汉字、点、下划线和短横线。英文字母不区分大小写。
- 密码长 12 到 256 个 UTF-16 码元，保留首尾空白，不能全为空白。服务端采用 ASP.NET Core Identity 的 PasswordHasher，数据库仅保存带盐摘要。
- 账户接口请求体上限 8 KiB。注册、登录、改密共享每个来源 IP 每分钟 20 次的固定窗口限流。反向代理须正确配置客户端 IP 且只信任受控的代理，限流计数保存在进程内存中。
- 令牌由 32 个随机字节编码生成，数据库中只保存令牌的 SHA-256 摘要。令牌没有时间期限，服务重启后仍可用。每个账户最多保留最近签发的 20 枚，超限撤销最早的会话。
- 失窃的令牌可持续访问数据，直到被撤销。发现异常时使用可信设备改密。撤销在下一次请求生效，已通过验证并开始传输的请求可能继续。
- `Identity__InviteCode` 为空或未设置时允许任何人注册。公网个人部署建议在受保护的服务环境文件中配置足够长的随机邀请码，注册时将其作为 `inviteCode` 提交。邀请码可重复使用，修改后不影响已有用户登录。

## 常见响应

| 状态码 | 原因 |
| --- | --- |
| 400 | 输入格式或长度不合规 |
| 401 | 登录失败、令牌缺失或失效 |
| 403 | 邀请码错误或当前密码错误 |
| 409 | 用户名已存在或更新凭据时发生冲突 |
| 413 | 请求体过大 |
| 429 | 请求频率过高，按 `Retry-After` 指定的秒数等待后再试 |

## 回归测试

使用隔离的数据目录启动服务，再运行 `python tests/identity.py http://127.0.0.1:5239`。每次测试会创建一个随机账户。若注册需要邀请码，测试客户端也要设置同一环境变量 `Identity__InviteCode`。仅在刚启动且未接收过其他流量的实例上追加 `--limits` 检验 429，以免消耗其他测试的限流额度。
