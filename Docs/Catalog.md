# 文件目录与回收站

所有请求带 `Authorization: Bearer <token>`。文件与文件夹共用 ID 和操作端点。所属用户来自令牌。根目录用 `null` 表示，其他目录用接口返回的 `id` 表示。JSON 请求体最多 32 KiB。

## 目录与搜索

| 方法和路径 | 输入 | 返回 |
| --- | --- | --- |
| `GET /api/files` | 可选查询参数 `parentId`、`q`、`offset`、`limit` | 分页对象 |
| `GET /api/files/{id}` | 单项 ID | 文件或目录条目 |
| `POST /api/folders` | `{"name":"资料","parentId":null}` | 201 和新目录条目 |
| `PATCH /api/files/{id}` | `{"name":"合同.pdf"}` | 更新后的条目 |
| `DELETE /api/files/{id}` | 单项 ID | 移入回收站，204 |
| `GET /api/storage` | 无 | 空间统计 |

不提供关键字时只列出直接子项。带 `q` 时搜索全部正常条目，若同时带 `parentId` 则递归搜索该目录下的内容。按名称的字面子串匹配，ASCII 字母忽略大小写，中文支持直接匹配，`%` 和 `_` 没有通配含义。空白关键字等同于未指定。文件夹排在前面，其次按名称、ID 排序。

分页从 `offset=0` 开始，`limit` 默认 100，可取 1～200。每次读取的总数和本页条目来自同一数据库快照。客户端可将 `offset` 增加本页条目数来翻页。时间戳为 UTC Unix 毫秒，大小以字节计。目录自身大小为 0。

```json
{
  "items": [
    {
      "id": "e4f06bdc7880479a8083054a41845cc1",
      "parentId": null,
      "name": "资料",
      "isDir": true,
      "size": 0,
      "hash": null,
      "created": 1797768000000,
      "updated": 1797768000000,
      "deleted": null
    }
  ],
  "total": 1,
  "offset": 0,
  "limit": 100
}
```

## 批量操作

`POST /api/files/batch` 接收以下格式。操作在一个写事务内执行，失败会整体回滚，不覆盖同名项。只操作一个条目时也可传单元素数组。

```json
{
  "action": "move",
  "ids": ["文件或目录ID", "另一条目ID"],
  "parentId": "目标文件夹ID"
}
```

| action | 行为 |
| --- | --- |
| `move` | 移到目标目录。省略目标时移至根目录。 |
| `copy` | 复制到目标目录，省略目标时复制到根目录。复制目录时保留内部结构，跳过回收站内容。单次总共最多复制 5000 个条目。 |
| `delete` | 将所选条目及其在用后代移至回收站。 |
| `restore` | 从回收站逐项恢复。指定 `parentId` 可改至其他目录，传入空字符串可强制放到根目录。 |
| `purge` | 彻底删除指定回收组，无法撤销。 |

`ids` 须为 1～100 个互不相同的条目 ID。移动、复制、删除时不能同时选择目录及其后代，目标也不能是所选目录或其后代。成功返回 `{"ids":[...]}`，顺序与请求一致。复制操作返回新 ID，其他操作返回原 ID。

## 回收站

| 方法和路径 | 行为 |
| --- | --- |
| `GET /api/trash?offset=0&limit=100` | 按删除时间倒序列出回收组的根条目，返回格式与目录分页相同。 |
| `POST /api/trash/{id}/restore` | 恢复整组并返回根条目，可用查询参数 `parentId` 指定目标。 |
| `DELETE /api/trash/{id}` | 永久删除该组，204。 |
| `DELETE /api/trash` | 永久清空当前用户的回收站，204。 |

默认恢复至原父目录。恢复时若原父目录仍在回收站或已永久删除，条目回到根目录。若先删除 `资料/旧文件` 再删除 `资料`，它们形成两个独立回收组。恢复或清除 `资料` 都不会改变 `旧文件` 所在组。若希望批量恢复时保留原层级，请先传父目录组，再传子项组。目标存在同名项时返回 409，可先重命名冲突项，或另选恢复目录。

## 空间与错误

`GET /api/storage` 返回以下字段。

| 字段 | 含义 |
| --- | --- |
| `quotaBytes` | 服务端共享逻辑配额 |
| `availableBytes` | 当前可分配空间，考虑全局配额、磁盘余量和上传预留。其他请求可能同时占用该空间。 |
| `activeBytes`、`trashBytes`、`uploadBytes` | 当前用户有效文件、回收站、上传预留的字节数。上传从创建起按申报的完整大小预留。 |
| `usedBytes` | 当前用户以上三项之和。共享同一内容的副本分别占用逻辑配额。 |
| `files`、`folders` | 当前用户正常状态的文件和目录数量。 |

删除到回收站仍占配额。彻底删除后释放逻辑配额，无引用的实体文件由后台清理。其他用户的副本不受影响。

| 状态码 | 常见原因 |
| --- | --- |
| 400 | 名称无效、分页参数越界、重复 ID、将文件作为目标目录 |
| 401 | 未携带有效令牌 |
| 404 | 目标不存在、属于其他用户或已不在当前操作范围内 |
| 409 | 同名冲突、选择重叠、目录循环 |
| 413 | 请求体过大或复制条目过多 |
| 507 | 可用空间不足 |

## 调用示例

用 Bash 设置 `BASE` 为服务根地址，在当前会话中提供 `TOKEN`，并用创建目录返回的 ID 设置 `FOLDER`。

```bash
curl -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -d '{"name":"资料"}' "$BASE/api/folders"

curl -G -H "Authorization: Bearer $TOKEN" \
  --data-urlencode "parentId=$FOLDER" --data-urlencode "q=报告" "$BASE/api/files"

curl -H "Authorization: Bearer $TOKEN" "$BASE/api/storage"
```

在临时测试实例上运行 `python tests/catalog.py http://127.0.0.1:5239`。测试会新建两个随机账号，使用独立目录并清空这两个账号的回收站。若启用了邀请码，测试进程需设置 `Identity__InviteCode`。
