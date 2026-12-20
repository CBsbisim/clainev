# ✦ Clainev — MVP 上手指南

用 Claude 改 Windows 桌面的 AI 助手（Rainmeter 负责画桌面组件）。

---

## 0. 你需要准备的 🧰

| 东西 | 怎么装 |
|---|---|
| Windows 10 / 11 | — |
| .NET 8 SDK | 终端里运行 `winget install Microsoft.DotNet.SDK.8` |
| Rainmeter | 终端里运行 `winget install rainmeter`，或者去 rainmeter.net 下载安装 |
| Claude API key | 在 Claude Console 创建（文档：https://docs.claude.com） |
| 编辑器（可选） | Visual Studio 2022（勾选 “.NET 桌面开发”）、Rider 或 VS Code |

---

## 1. 选择模式 🔑

| 模式 | 什么时候用 | 怎么开 |
|---|---|---|
| 🧑‍💻 **开发者模式** | 你自己开发、调试 | 设置你自己的 API key（见下面） |
| 💎 **正式模式** | 给用户用：£1 买 App，含约 50 次，用完再充值 | 部署 `Clainev-Server`，把网址填进 `Services/Wallet.cs` 的 `DefaultServerUrl`（详见服务器的 README） |

**开发者模式**：打开 PowerShell 运行下面这行（引号里换成你的 key），然后**重开终端**：

```powershell
setx ANTHROPIC_API_KEY "sk-ant-xxxxxxxx"
```

默认模型是 `claude-haiku-5-5`（便宜又够用）。正式模式下，模型由服务器决定。

**正式模式第一次打开时**：Clainev 会先请用户粘贴激活码（`CLNV-XXXX-XXXX-XXXX`）。还没有激活码的话，点右上角「🔑 Get a code」会打开购买页。

---

## 2. 跑起来 ▶️

```powershell
cd 你解压的路径\Clainev
dotnet run
```

第一次启动时会自动做这些事：

1. 📝 记下你原来的桌面（图标是否显示 + 原壁纸），存到 `%LOCALAPPDATA%\Clainev\state.json`
2. 📦 把自带皮肤复制到 `文档\Rainmeter\Skins\Clainev`
3. 🚀 启动 Rainmeter，加载 **时钟 / Dock / 右下角 AI 圆点**
4. 🙈 **隐藏**桌面图标（只是隐藏，文件一个都不会删）
5. 💬 屏幕中间弹出 AI 对话窗

---

## 3. 怎么用 💬

试试这些：

- “换成粉紫色渐变壁纸，字体用 Georgia”
- “时钟放到左上角，再大一点”
- “Dock 第 4 格换成 Spotify”
- “我想要极简黑白风”
- “把桌面图标显示回来”

| 操作 | 方式 |
|---|---|
| 🔑 激活 | 正式模式下，在对话框里粘贴激活码（大小写、空格、横杠都不影响）。换电脑时重新输入同一个码，余额会保留 |
| 💎 余额 / ＋ Top up | 正式模式下显示：点 💎 刷新余额，点「＋ Top up」打开付款页 |
| ↩ Undo | 点 **Undo**：一次撤回 AI 对**上一条消息**做的所有修改 |
| 🙈 隐藏 AI | 点 **Hide** / 按 `Esc` / 按 `Ctrl + Alt + G` |
| 👀 唤醒 AI | 点**右下角 AI 圆点** / 按 `Ctrl + Alt + G` |
| ⏻ 退出 | 点 **Restore & quit**：图标、壁纸恢复原样，组件关掉 |

---

## 4. 项目结构 🗂️

```
Clainev/
├─ App.xaml(.cs)            启动入口：单实例 + “--wake” 唤醒 + 桌面初始化
├─ MainWindow.xaml(.cs)     AI 对话窗：发消息、撤销、隐藏、快捷键
├─ Services/
│  ├─ ClaudeClient.cs       Claude 调用 + tool use 循环（预付费走服务器 / 开发者直连）
│  ├─ Wallet.cs             ⭐ 激活码、钱包、余额、充值链接；服务器网址也在这里填
│  ├─ DesktopTools.cs       ⭐ AI 能用的工具白名单（想加功能就改这里）
│  ├─ Rainmeter.cs          用命令行 bang 控制 Rainmeter，读写 Variables.inc
│  ├─ DesktopSetup.cs       首次布局 / 恢复原桌面
│  ├─ UndoStack.cs          每条消息前存快照 → 撤销
│  ├─ DesktopIcons.cs       显示 / 隐藏桌面图标（Windows 自带开关）
│  ├─ Wallpaper.cs          纯色 / 渐变 / 图片壁纸
│  ├─ AppPaths.cs           各种路径
│  └─ Native.cs             Win32 API
└─ Skins/Clainev/         默认 Rainmeter 皮肤
   ├─ @Resources/Variables.inc   所有组件共享的颜色、字体、Dock 应用（AI 改的就是这个文件）
   ├─ Clock/Clock.ini
   ├─ Dock/Dock.ini
   └─ Wake/Wake.ini         右下角唤醒圆点
```

### 它是怎么工作的

1. 你输入一句话，`ClaudeClient` 把它和工具清单一起发给 Claude
2. Claude 回复要调用哪些工具，比如 `set_theme`、`move_widget`
3. `DesktopTools` 校验参数后执行：改 `Variables.inc`，再给 Rainmeter 发 `!Refresh` 或 `!Move`
4. 结果回传给 Claude，Claude 再用一句话告诉你改了什么

👉 Claude **不能运行任意代码**，只能用你给的工具，所以安全、可控，也都能撤销。

---

## 5. 常见问题 🩹

| 问题 | 解决 |
|---|---|
| “没找到 Rainmeter.exe” | 确认装在 `C:\Program Files\Rainmeter`；装在别处的话，运行 `setx CLAINEV_RAINMETER "完整路径\Rainmeter.exe"` |
| “没有找到 ANTHROPIC_API_KEY” | 重新执行第 1 步，然后**重开终端** |
| 组件没出现 | 右键任务栏的 Rainmeter 图标 → Manage → Refresh all，或者重启 Clainev |
| 位置不对（高 DPI 屏） | 直接让 AI 帮你挪，或者用鼠标拖动（Rainmeter 会记住位置） |
| 想从头重来 | 退出后删掉 `文档\Rainmeter\Skins\Clainev` 和 `%LOCALAPPDATA%\Clainev` |

---

## 6. 下一步路线 🗺️

- [x] **收费系统**：见 `Clainev-Server`（£1 激活码 + 点数包、Stripe、按 token 扣费）
- [ ] **安装包**：用 Inno Setup 打包 → 安装时静默装 Rainmeter（`Rainmeter-x.x.exe /S /AUTOSTARTUP=0 /RESTART=0`）→ 附上 Rainmeter 的 GPL v2 许可证
- [ ] **开机自启**：把 Clainev 加到启动项
- [ ] **更多工具**：天气组件、待办组件、整套主题预设、多显示器
- [ ] **代码签名**：避免被 SmartScreen 拦截
