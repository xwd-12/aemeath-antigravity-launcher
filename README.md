# Aemeath Antigravity Companion

> 《鸣潮》爱弥斯（Aemeath）「赠予雪中的你」主题 Antigravity 桌面一体化定制套件：
> **无闪屏开机动画启动器** + **对话框专属挂件桌宠** + **4K 动态 / 静态水彩壁纸方案**。

## 目录

- [功能一览](#功能一览)
- [目录结构](#目录结构)
- [快速开始](#快速开始)
- [桌宠操作与语音包](#桌宠操作与语音包)
- [壁纸配置方案](#壁纸配置方案)
- [配置项说明](#配置项说明)
- [维护清单](#维护清单)
- [许可与声明](#许可与声明)

---

## 功能一览

### 1. 开机动画启动器（Launcher + WebView2）

- **并行冷启动**：双击桌面快捷方式后，后台同步拉起 `Antigravity.exe`，前台以全屏无闪屏 WebView2 播放约 7.8 秒的双幕电影级过渡动画。
- **双幕一镜到底**：第一幕扩景草地推拉转冷与手写雪花标题 → 原画纸飞机 3D 掠空羽化转场 → 第二幕 4K 星夜爱弥斯接机与反重力星尘，最后余弦缓出无缝切换至主界面。
- **热替换素材与音频**：支持直接替换 `assets/` 内的图片与外挂配乐 `assets/boot.mp3`（缺省自动启用 Web Audio 合成音效），无需重新编译。
- **安全与兜底**：内置单实例互斥、多显示器 DPI 自适应、`Esc` 一键跳过、超时自动退出及淡出期鼠标穿透，避免遮挡或卡死主界面。

### 2. 对话框专属桌宠（`--pet`）

- **紧贴对话框上沿**：自动跟随 Antigravity 主窗口显隐，仅在对话框顶部水平轨道活动，不挡代码与消息正文。
- **双 Q 版造型**：内置正视版「挥剑小爱」（`pet_aemeath_sword.png`）与「空眼小爱」（`pet_aemeath_blank.png`），支持切换或定时自动随机切换。
- **自然交互反馈**：默认安静坐守（可选右键开启离散小跳巡逻）；拖动时带有速度阻尼摆动、三阶段台词气泡、落地微弹跳及柔和内置触感音效。
- **拖动语音包热扩展**：支持在 `assets/voice/` 放入自定义 `.wav` / `.mp3` 语音片段，点击、拎起、放下时自动随机播放。
- **精准轨道校准**：右键菜单支持 `上移/下移 6px`、`轨道宽度加宽/缩窄 40px`，也支持按住 `Shift + 左键拖动` 直接对齐任意分辨率或新版本界面。

### 3. 壁纸方案（静态水彩 + 4K 动态星空）

- **仓库内置静态壁纸**：附带扩画提亮水彩壁纸 `assets/wallpaper_watercolor_elegant.jpg`，可直接导入使用。
- **推荐 4K 动态壁纸**：提供 Steam 创意工坊 4K 视频壁纸（ID `3661612752`）的获取入口及 Obsidian Prism 插件暗房调色思路，详见 [wallpaper/README.md](wallpaper/README.md)。

---

## 目录结构

```text
aemeath-antigravity-launcher/
├── Launcher/                  # .NET 8 WPF 启动器与桌宠源码
│   ├── App.xaml.cs            # 单实例调度、启动器 / --pet / --preview 入口
│   ├── MainWindow.xaml.cs     # 全屏 WebView2 无闪屏开机动画宿主
│   ├── PetWindow.xaml.cs      # 对话框轨道桌宠、UIA/回退定位、物理摆动与交互
│   ├── PetSoundPlayer.cs      # 内置轻柔合成音效与 assets/voice/ 自定义语音播放
│   ├── AntigravityProcessManager.cs  # Antigravity 路径探测、窗口监听与前台激活
│   └── LauncherConfig.cs      # config.json 配置模型与持久化
├── web/                       # 开机动画前端（HTML / CSS / Canvas 2D 编排引擎）
├── assets/                    # 开机画面、桌宠立绘、静态壁纸、托盘图标与语音包目录
│   └── voice/                 # 自定义桌宠语音包目录（drag_start / drag_drop / click）
├── wallpaper/                 # 4K 动态壁纸与 Obsidian Prism 暗房配置说明
├── preview/                   # 离线无头浏览器录制脚本（可导出 MP4 / GIF / 关键帧）
├── config.example.json        # 默认配置模板（首次安装自动复制为 config.json）
├── setup_shortcut.ps1         # 一键编译并生成桌面 Antigravity 快捷方式
└── MAINTENANCE.md             # 后续维护清单与排障手册
```

---

## 快速开始

### 环境要求

- Windows 10 / 11（x64）
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（编译用；运行仅需 .NET 8 Desktop Runtime）
- Microsoft Edge WebView2 Runtime（Windows 11 默认自带）
- 已安装 Antigravity 客户端

### 一键编译与安装

```powershell
# 1. 克隆仓库
git clone https://github.com/xwd-12/aemeath-antigravity-launcher.git
cd aemeath-antigravity-launcher

# 2. 编译 Release 并创建桌面 Antigravity 快捷方式（自动生成 config.json）
powershell -ExecutionPolicy Bypass -File .\setup_shortcut.ps1
```

完成后双击桌面的 **Antigravity** 快捷方式即可体验完整流程（开机动画 → 自动拉起 Antigravity → 桌宠就位）。

### 常用调试命令

```powershell
# 仅预览开机动画（不拉起 Antigravity）
.\Launcher\bin\Release\net8.0-windows\AemeathLauncher.exe --preview

# 单独拉起桌宠（适合 Antigravity 已在运行时快速重启桌宠）
.\Launcher\bin\Release\net8.0-windows\AemeathLauncher.exe --pet

# 录制离线无头预览视频（详见 preview/README.md）
node .\preview\record_preview.mjs
```

---

## 桌宠操作与语音包

| 操作 | 效果 |
| :--- | :--- |
| 左键单击 | 轻拍互动，弹出台词并播放点击音效 / 自定义语音 |
| 左键水平拖动 | 沿对话框上沿自由移动，带拎起 / 长拖 / 放下三段反馈 |
| `Shift` + 左键拖动 | 自由校准模式，对齐新界面后自动保存新高度与轨道中心 |
| 右键菜单 | 切换外观、自动随机切换、开关音效、开关小跳巡逻、微调高度与轨道宽度 |

如需添加真人语音包，直接将 `.wav` 或 `.mp3` 放入以下目录（免编译热加载）：

- `assets/voice/drag_start/` — 拎起拖动时播放
- `assets/voice/drag_drop/` — 松手落位时播放
- `assets/voice/click/` — 单击互动时播放

---

## 壁纸配置方案

由于 4K 动态视频壁纸（167.5 MB）超过 GitHub 单文件 100 MB 上限且为 Steam 创意工坊第三方作品，仓库采用「**静态水彩直出 + 动态视频工坊链接与暗房参数说明**」的组合方案。

详细导入步骤与深蓝星空暗房参数见 [wallpaper/README.md](wallpaper/README.md)。

---

## 配置项说明

首次运行会基于 `config.example.json` 生成本地 `config.json`（已加入 `.gitignore`，避免提交本机路径与运行期状态）。

| 配置项 | 默认值 | 说明 |
| :--- | :--- | :--- |
| `antigravityPath` | `""` | 留空时自动探测默认安装路径与注册表，找不到时弹窗选择 |
| `maxWaitSeconds` | `10` | 开机动画等待 Antigravity 主窗口的最长秒数 |
| `maximizeOnLaunch` | `true` | 启动完成后是否自动最大化 Antigravity 窗口 |
| `audio.mute` | `true` | 是否静音开机动画音效（改为 `false` 开启音效或播放 `assets/boot.mp3`） |
| `pet.enabled` | `true` | 是否随启动器自动启动桌宠 |
| `pet.skin` | `"sword"` | 默认外观：`sword`（挥剑小爱）或 `blank`（空眼小爱） |
| `pet.size` | `112` | 桌宠显示尺寸（DIP） |
| `pet.fallbackRailBottom` | `116` | 回退轨道距窗口底部的基准距离（px） |
| `pet.railOffsetY` | `0` | 桌宠垂直微调偏移量（正值向下，右键可按 6px 步进调整） |
| `pet.railExtraWidth` | `0` | 轨道总宽度增量（右键可按 40px 步进加宽或缩窄） |
| `pet.patrolEnabled` | `false` | 是否开启偶尔小跳巡逻（默认安静坐守） |
| `pet.soundEnabled` | `true` | 是否开启点击与拖动反馈音效 / 自定义语音包 |
| `pet.autoRandomSwitch` | `true` | 是否定时自动在两套 Q 版造型间随机切换 |

---

## 维护清单

日常使用中哪些地方可能受系统、分辨率或软件更新影响，以及对应的一键修复方法，已整理在 [MAINTENANCE.md](MAINTENANCE.md)。

---

## 许可与声明

- 本仓库的启动器源码、桌宠逻辑、前端编排脚本与构建脚本基于 [MIT License](LICENSE) 开源。
- 项目中涉及的《鸣潮》爱弥斯角色形象与二次创作图片素材版权归库洛游戏及原作者所有，仅限个人学习与桌面美化用途，请勿用于任何商业分发。
