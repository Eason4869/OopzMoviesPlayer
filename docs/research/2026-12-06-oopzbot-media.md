# Oopzbot 音视频与登录共存调研

日期：2026-12-06。源码审阅，不代表已经完成真实音视频互通测试。

后续进展：已采用独立指令账号与桌面放映账号的双账号方案，并通过 B 站真实频道放映及声音验收；最终发布版本调整为 0.2.0。详见 [验证记录](../validation/0.2.0.md)。下文保留调研当时的结论。

## mete0rxsc/Oopzbot

审阅版本：`16cbfae9f75bec8b1650be18a6e66a96b1486566`。

- `src/oopz_password_login.py` 的账号密码登录启动 headless Playwright，加载 `https://web.oopz.cn/#/login`，填写官方网页并收集会话。这不是纯 HTTP 登录，不能直接满足放映员不依赖 Oopz 网页的要求。
- `src/oopz_client.py` 的 WebSocket 认证使用 person、deviceId、signature、platformName=web。没有发现同账号与桌面客户端互不挤下线的专门实现或保证。
- `src/oopz_api.py` 的 `enter_channel` 请求 `/area/v2/channel/enter`，VOICE 模式传入 pid 等字段，获取语音房信息。
- `src/voice_client.py` 通过无头 Chromium 执行本地 `agora_player.html`。该页面加入声网房间、创建音频轨道并 publish，因此其点歌传输不需要 Oopz 桌面客户端。
- 在应用源码中未找到原生屏幕共享会话创建、屏幕轨道发布的对应实现；声网 SDK 自身有视频能力，并不能证明 Oopz 已授权该会话发布屏幕视频或会在客户端显示共享入口。

源码：[登录](https://github.com/mete0rxsc/Oopzbot/blob/16cbfae9f75bec8b1650be18a6e66a96b1486566/src/oopz_password_login.py)、[WebSocket](https://github.com/mete0rxsc/Oopzbot/blob/16cbfae9f75bec8b1650be18a6e66a96b1486566/src/oopz_client.py)、[进房](https://github.com/mete0rxsc/Oopzbot/blob/16cbfae9f75bec8b1650be18a6e66a96b1486566/src/oopz_api.py)、[音频发布](https://github.com/mete0rxsc/Oopzbot/blob/16cbfae9f75bec8b1650be18a6e66a96b1486566/src/agora_player.html)。

## tangqingfeng7/Oopzbot 的网页屏幕共享

`plugins/screen_share/service.py` 要求自行配置声网 app_id 和 app_certificate，创建独立 `oopz-share-<session>` 房间；前端发布屏幕轨道，观众通过 `/screen-share/w` 链接进入。该功能不是向 Oopz 原生屏幕共享入口发布视频，不能作为无客户端原生共享已经可用的证据。

源码：[共享服务](https://github.com/tangqingfeng7/Oopzbot/blob/main/plugins/screen_share/service.py)、[发布与观看](https://github.com/tangqingfeng7/Oopzbot/blob/main/plugins/screen_share/client/app.ts)。

## 当前结论与验证边界

独立文字消息已在真实频道验证。参考实现提供了独立语音发布路线，原生视频共享尚缺共享会话信令、有效的视频发布授权以及观众端入口识别验证。不能从“点歌成功”推出“后台视频共享成功”。

同账号共存尚未验证：需要分别检查密码登录、WebSocket 认证、自动续期是否使已有客户端会话失效。更换本地监听端口不会改变服务端的账号会话策略；固定设备 ID 也不能单独证明共存。

本次先增加会话拒绝保护：收到认证拒绝后不自动密码重登，保存需要重新登录状态及原设备标识，重启后继续暂停；显式登录仍可恢复。这消除自动反复争抢，不解决第一次登录可能使其他会话下线的问题。未为本次调研再次登录真实主账号。

本地验证：`node tests/player-quality.mjs`；`dotnet run --project tests/OopzBackend.Checks --no-restore`。覆盖画质菜单限制、1080p 优先、自动兜底，以及认证拒绝后跨轮询/重启不自动重登、旧请求不破坏新会话。NuGet 漏洞数据源当时不可达，包漏洞审计未通过验证。

Release 条件保持不变：同账号或单会话方案确定、真实点播到画面与声音共享验收通过之后，才发布 0.1.0-dev.2。
