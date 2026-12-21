# EasyNetdisk 0.3.0 双端客户端

## 使用

| 文件 | 用途 |
| --- | --- |
| `Release/EasyNetdisk-Setup.exe` | Windows x64 当前用户安装程序，默认安装到 `%LOCALAPPDATA%\Programs\EasyNetdisk` |
| `Release/Windows/EasyNetdisk.Client.exe` | 免安装入口，复制时保留整个 Windows 文件夹 |
| `Release/EasyNetdisk.apk` | 签名 APK，Android 7.0 起，包含 arm64-v8a 和 x86_64 |
| `EasyNetdisk.Client/bin/Debug/` | 本地 Windows 与 Android 调试输出 |

Windows 产物自带运行时，未使用可信发布者证书签名。当前站点由 `MainPage.xaml.cs` 的 Site 指定。注册需要部署时设置的邀请码。登录令牌交给设备的安全存储，密码不会写入传输记录。账号页可以修改密码或注销所有会话。

- 在文件页用右上角菜单上传剪贴板图片，长列表每页 48 项，排序和全选作用于本页。直接点图片预览，预览上限为 32 MiB。
- 宽窗口可展开左右两栏，窄窗口用“更多操作 → 切换到另一目录页”。选择文件后可以复制或移动到另一栏，也可以另选目标目录。
- 传输列表显示进度、速度、重试和暂停。两项任务可同时运行。重启后未完成任务进入暂停状态，保留原文件再继续。移动端由系统回收进程或清理缓存后，可能需要重新选取上传源。
- Windows 可拖入文件，在“我的”中最小化到托盘。下载目录是用户目录下的 `Downloads/EasyNetdisk`。
- Android 可从文件管理器或相册分享到 EasyNetdisk。上传需先暂存，请给大文件留出空间。下载默认留在应用私有目录，卸载前请在已完成的任务菜单中另存或分享。Android 10 起可导出到 `Download/EasyNetdisk`。
- 从有本地文件的已完成任务中创建二维码。同一私有 IPv4 子网中的设备可以通过临时 HTTP 地址下载该文件。只在可信 Wi-Fi 中使用，链接持有者无需登录。保持分享窗口开启，关闭或 10 分钟后失效。该链接不能在公网访问。Android 17 的权限处理参考 [Android 局域网访问说明](https://developer.android.com/privacy-and-security/local-network-permission)。

## 构建与签名

使用 .NET 11 SDK、MAUI 工作负载、Windows SDK、Android SDK 37、JDK 21 和 PowerShell 7。设置 ANDROID_HOME 和 JAVA_HOME 后，在仓库根目录执行。Windows 安装程序依赖系统 .NET Framework 编译器。构建前关闭正在运行的同目录程序。

```powershell
$android = @("-p:AndroidSdkDirectory=$env:ANDROID_HOME", "-p:JavaSdkDirectory=$env:JAVA_HOME")
dotnet restore EasyNetdisk.Client @android
dotnet build EasyNetdisk.Client -f net11.0-windows10.0.19041.0 -c Debug
dotnet build EasyNetdisk.Client -f net11.0-android -c Debug @android
dotnet publish EasyNetdisk.Client -f net11.0-windows10.0.19041.0 -c Release -r win-x64 --self-contained true -o Release/Windows
./packaging/windows/Build-Setup.ps1 -SmokeTest
./packaging/windows/Build-Setup.ps1
dotnet publish EasyNetdisk.Client -f net11.0-android -c Release @android -o work/mobile
./packaging/Sign-Android.ps1
```

签名脚本使用 `work/private/android-release.jks` 和 `work/private/android-sign.pass`。本机已创建签名身份。请将两份文件分别加密备份，避免将它们连同构建日志或源码一起发布。换电脑时应恢复同一身份，递增 ApplicationVersion 后构建。仅第一次建立独立签名身份时才传入 `-CreateKey`。用新身份签名的 APK 无法覆盖旧身份的安装。

## 测试边界

本机隔离使用开发模式的临时服务器，禁止针对正式账号运行测试。下面在新 PowerShell 会话启动服务。

```powershell
$env:Disk__Root = Join-Path (Get-Location) ("work/smoke-" + [guid]::NewGuid())
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:43629'
dotnet run --no-launch-profile --project EasyNetdisk.Server
```

另开一个终端执行 `dotnet run --project tests/ClientSmoke -- http://127.0.0.1:43629`。Windows Debug 界面测试需将 Disk__Root 设置为上面创建的同一个绝对路径，设置 `$env:EASYNETDISK_UI_SMOKE='1'` 后启动调试 EXE。查看临时目录里的 `ui-smoke.txt`，测试结束后关闭两个测试终端。正式版不包含此入口。

本轮通过服务端联调、Windows 窗口与安装程序冒烟测试、APK 签名和 16 KiB 对齐检查。Windows 上模拟紧凑布局只覆盖了视图逻辑。小米设备还需验证系统文件选择、跨应用分享、锁屏后继续传输、局域网二维码与升级安装。

[按文件学习 MAUI](../EasyNetdisk.Client/trace.md)
