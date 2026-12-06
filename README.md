# Oopz 放映员

Oopz 放映员是一个 Windows 放映工具。它监听指定 Oopz 文字频道的点播指令，用内置网页播放器播放 B 站或腾讯视频，并通过 Oopz 桌面客户端把播放器画面和声音分享到指定语音频道。

## 下载与使用

`0.2.0` 使用双账号：**指令账号**在应用内后台登录，**放映账号**登录官方桌面客户端。真实频道已验证 `%帮助` 的后台收发，以及 B 站点播、播放全屏、自动进房、1080p60 共享和观众端画面声音。

1. 从 [GitHub Releases](https://github.com/Eason4869/OopzMoviesPlayer/releases) 下载 Windows x64 的 `OopzMoviesPlayer.exe`，双击运行。单文件版包含 .NET 运行时。网页功能需要 [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。
2. 打开「Oopz 管理」里的「登录或切换指令账号」，输入指令账号的大陆手机号和密码。登录过程和结果显示在同一个弹窗，不打开 Oopz 网页。密码保存在当前 Windows 用户的凭据管理器，重启优先复用已保存会话；授权失效时会提示重新登录。
3. 选择要监听的域、文字频道和放映语音频道并保存。文字消息来自放映员直连的 Oopz WebSocket，程序会按当前域和频道 ID 筛选指令。
4. 在「视频源」中登录 B 站或腾讯视频，并设置默认来源。网页会话由本地 WebView2 配置保存。
5. 安装 Oopz 桌面客户端并登录另一个放映账号，两个账号都加入同一域。在「Oopz 管理」点「识别客户端账号」绑定当前客户端账号 ID。放映员只在共享时需要客户端，平时后台监听和文字回复不需要客户端窗口。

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
| `%帮助` | 通过后台接口按域、频道 ID 回复使用说明，并回读核对。 |

B 站和腾讯视频优先选择 1080p，片源画质不足时使用可用的最高画质；无法识别或切换失败时尝试「自动」，不因画质识别失败阻断共享。Oopz 共享配置为播放器窗口、1080p、60 帧并带程序声音。实际可用选项取决于客户端与账号。

片名搜索优先选择相关电影、电视剧和动漫节目，未找到相关节目时再播放 UP 主视频，也支持官方播放链接。视频进入播放全屏后先暂停，随后自动双击语音频道、点击本人头像卡片的屏幕共享，按完整名称 `Oopz放映员 · 播放器` 选择来源；确认共享启动后继续播放。共享失败时保持暂停。

内置网页的音频通过主进程输出，解决 Oopz 仅捕获窗口所属进程、遗漏 WebView2 子进程声音的问题。不会采集麦克风或其他应用声音。音频中断时暂停影片并提示重新点播。

登录与消息处理参考 [Ooptra](https://github.com/Eason4869/Ooptra)，必要的协议适配组件随程序提供，不连接外部 Ooptra 或 OneBot，也不通过 Oopz 网页登录、监听或发信。视频源播放仍使用 WebView2。会话经 Windows 当前用户加密后保存在本机，不随 EXE 分发。

指令账号与放映账号必须不同，程序会核验账号 ID。服务端拒绝已保存会话后暂停自动密码重登，重启后保留此状态，防止反复争抢登录。无客户端共享的源码调研见 [技术记录](docs/research/2026-12-06-oopzbot-media.md)。

当前完整实测覆盖 B 站测试片源；腾讯视频、会员及受保护片源的新音频转接链路尚未完成同等验收。网站的登录、播放权限、跨域音频策略可能影响可用性。桌面自动化需要可交互的 Windows 会话，锁屏、系统安全桌面和不同客户端布局仍可能阻断操作。验收范围见 [验证记录](docs/validation/0.2.0.md)。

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
