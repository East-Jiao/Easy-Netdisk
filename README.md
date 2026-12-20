# Easy-Netdisk

Easy-Netdisk 是一个面向个人和小团队的自托管网盘。你可以在自己的 Linux 服务器上保存文件，通过 HTTPS 在不同设备之间上传、搜索和下载，服务端不设置下载速率上限。实际速度取决于公网带宽、存储和设备网络。

服务端使用 C#、ASP.NET Core 和 SQLite，文件保存在本地磁盘。设计重点是低内存下的大文件传输、断点续传和按用户隔离的文件管理。Windows 和手机端计划共用 .NET MAUI 客户端。

[开发进度](todo.md) · [服务端接口](Docs/API.md) · [部署指南](Docs/Deployment.md) · [学习路线](EasyNetdisk.Server/trace.md)
