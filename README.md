# Oopz 放映员

Oopz 放映员是一个 Windows 放映工具。它监听指定 Oopz 文字频道的点播指令，用内置网页播放器播放 B 站或腾讯视频，并通过 Oopz 桌面客户端把播放器画面和声音分享到指定语音频道。

## 下载与使用

1. 从 [GitHub Releases](https://github.com/Eason4869/OopzMoviesPlayer/releases) 下载 Windows x64 的 `OopzMoviesPlayer.exe`，双击运行。单文件版包含 .NET 运行时。网页功能需要 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 打开「Oopz 管理」里的「内置 Oopz 登录」，使用 Oopz 官方网页完成登录。在网页进入要使用的域，然后关闭登录窗口以便后台识别。返回放映员，选择要监听的域、文字频道和放映语音频道，保存设置。
3. 在「视频源」中登录 B 站或腾讯视频，并设置默认来源。网页会话由本地 WebView2 配置保存。
4. 要自动进房和共享画面声音，请安装 Oopz 桌面客户端并登录放映账号。可在「Oopz 管理」里检查客户端路径。

首次启动时账号与频道配置均为空。应用默认最大化打开，窗口关闭按钮会把放映员隐藏到系统托盘。可在「设置」里调整开机启动、启动后隐藏到托盘和点播结束后的行为。

## 文字频道指令

| 指令 | 用途 |
| --- | --- |
| `%点播 片名` | 使用默认视频源搜索片名，也可粘贴支持的播放链接。 |
| `%B站点播 片名` | 在 B 站点播。 |
| `%腾讯点播 片名` | 在腾讯视频点播。 |
| `%暂停`、`%播放` | 暂停或继续当前影片，保留屏幕共享。 |
| `%下一部` | 播放队列中的下一部。队列为空时结束放映。 |
| `%停止` | 结束当前放映并清空队列。 |
| `%帮助` | 通过内置 Oopz 网页会话向文字频道回复使用说明。 |

B 站和腾讯视频优先选择 1080p，片源画质不足时使用可用的最高画质。Oopz 共享配置为播放器窗口、1080p、60 帧并带程序声音。实际可用选项取决于客户端与账号。

登录入口参考 [Ooptra](https://github.com/Eason4869/Ooptra)，直接打开 Oopz 官方登录页。放映员的本版文字监听和回复通过独立的网页会话完成。Ooptra 的 SDK 另有 WebSocket 事件订阅与按域、频道标识发送消息的实现，可作为后续协议接入的参考。

## 开发与打包

安装 .NET 10 SDK，在 Windows 上运行：

```powershell
dotnet run --project OopzProjectionist.csproj
```

生成包含 .NET 运行时的 Windows x64 单文件 EXE：

```powershell
dotnet publish OopzProjectionist.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=None -p:DebugSymbols=false -o publish/portable-win-x64
```

更新记录见 [CHANGELOG.md](CHANGELOG.md)。作者为彧晟Eason。
