# 双账号放映 Implementation Plan

> For agentic workers: use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** A 独立收发指令，B 桌面进房共享，真实帮助与点播验收后交付 EXE 并发布 0.2.0。

**Architecture:** 沿用进程内 OopzBackend 作为 A、OopzDesktop 作为 B、Dashboard 管理队列和播放器。A 的密码和令牌只用于接口，绝不传给桌面脚本。B 复用官方客户端登录，配置和界面不将进程存在等同于登录成功。

**Tech Stack:** .NET 10 / WinForms / WebView2 / PowerShell / HTML CSS JS。

**Spec:** 用户本轮明确授权双账号方案，沿用上一轮已确认的角色分工。双方加入同一域；A 具有文字频道收发权限，B 具有进房共享权限。账号分工须先核实，测试不重复登录同一个账号。

## Global Constraints

- 不使用 Oopz 网页登录、消息输入框或外部 OneBot/Ooptra 服务。
- 原有配置 Account 迁移为 B 的显示名称；A 的唯一 ID 来自后台会话，不手填。
- 视频优先 1080p，未知时自动兜底；共享 1080p60 与程序声音。
- 配置、账号、密码、令牌、测试日志不进入公开 EXE 或仓库。
- 发布前必须真实帮助回读通过，B 进房共享及画面声音验证通过；不能以源端预览冒充观众端通过。

## Review Focus

- A 和 B 误设为同账号：界面明确分工；已知 ID 相同应阻止双账号放映。
- A 未连接时 B 仍运行：分别显示状态，不能混称为已就绪。
- 旧配置字段兼容及首次启动为空。
- B 会话失效、域或语音房权限不足：报告具体失败，不自动用 A 的密码登录。
- 播放器初始化/画质失败/重复指令：保持队列、去重与取消行为正确。

### Task 1: 角色与管理界面

- [x] 新增角色设置迁移/状态回归测试，先确认失败。
- [x] AppSettings.cs 将旧 Account 兼容迁移为 BroadcastAccount；OopzBackend.cs 暴露 A 会话 ID 与状态，不暴露令牌。
- [x] ui/index.html、dashboard.js、style.css 拆成 A 与 B 并列区域，频道路由在下方；沿用 #203031、#135c4c、#fffef9、#dce1d9 和微软雅黑，控件左对齐，窄屏单列。
- [x] OopzCredentialStore.cs 登录弹窗明确为 A；Program.cs 状态消息拆分并连接 B 设置。
- [x] 通过测试、构建并截图审核。

### Task 2: 真实帮助与完整放映

- [x] 核实本地账号分工，复用已授权的放映员会话或在应用登录对话框配置 A。
- [x] 新构建真实主页发送/接收 %帮助，按 ID 回复并回读，确认 B 未被挤下线。
- [x] %点播 大雄兔 自动搜索开播、全屏、B 进房、选播放器与1080p60/声音，确认共享。
- [x] 验证接收端有画面和声音，及共享期间 A 仍能处理命令。

### Task 3: 交付与发布

- [x] 更新 README、CHANGELOG 和验收记录，运行相关回归，完成代码审查。
- [x] 发布干净自包含单文件 EXE；不夹带本地数据。
- [ ] 全部真实验收通过后提交、推送、创建 v0.2.0 tag 和 GitHub Release；验证附件可下载。
