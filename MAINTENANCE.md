# 维护清单（Maintenance Checklist）

本文档记录「开机动画 + 壁纸 + 桌宠」套件在日常使用、换机迁移及上游软件更新时需要关注和定期维护的要点。

## 维护优先级总览

| 模块 | 维护频率 | 主要触发原因 | 处理方式 |
| :--- | :--- | :--- | :--- |
| 桌宠轨道位置与尺寸 | 中 | 更换显示器分辨率/DPI、Antigravity 界面改版 | 右键菜单微调或 `Shift + 拖动` 自动保存 |
| 桌宠窗口绑定 | 低 | Antigravity 变更主进程名称 | 修改 `AntigravityProcessManager.cs` 进程名并重编 |
| 开机启动器与快捷方式 | 低 | 移动项目目录、重装 Antigravity、更换电脑 | 重跑 `setup_shortcut.ps1` 或清空 `antigravityPath` |
| 4K 动态壁纸与暗房参数 | 低 | 换机重装、Obsidian Prism 插件升级重置配置 | 按 `wallpaper/README.md` 重新订阅导入并恢复参数 |
| 素材与拖动语音包 | 按需 | 新增语音切片或替换立绘 / 开机图 / BGM | 直接热替换 `assets/` 文件，无需重编译 |

---

## 1. 桌面伴侣桌宠（最常需要微调）

### 1.1 轨道对齐与高度偏移

当前 Antigravity（Chromium/Electron 架构）在 UI Automation 树中可能不暴露标准输入框控件，桌宠会自动回退到窗口相对坐标轨道（默认宽度 `Clamp(winW * 0.56, 320, 880)`，基准底距 `fallbackRailBottom = 116`）。

遇到以下情况时可能需要微调：

- 更换显示器分辨率或调整 Windows 缩放比例（如 125% ↔ 150%）。
- Antigravity 官方更新调整了底部聊天输入框的宽度、高度或水平居中位置。

免改代码校准方法：

1. **微调高度**：右键桌宠 → `上移 6px` 或 `下移 6px`（自动写入 `config.json` 的 `pet.railOffsetY`）。
2. **微调左右范围**：右键桌宠 → `轨道宽度：加宽 40px` 或 `缩窄 40px`（自动写入 `pet.railExtraWidth`）。
3. **大幅重定位**：按住 `Shift + 左键拖动` 桌宠直接放到新对话框上沿，松手即自动保存新的底距与中心比例。
4. **坐标排查**：查看项目根目录生成的 `rail_debug.txt`，可读取当前的 `source`（UIA/Fallback）、`scale`、窗口尺寸与有效轨道边界。

### 1.2 进程名与窗口捕获

`Launcher/AntigravityProcessManager.cs` 通过 `Process.GetProcessesByName("Antigravity")` 查找主窗口。如果未来 Antigravity 更名主进程，修改该处名称并重新编译即可。

### 1.3 语音包与立绘热更新

- **拖动/点击语音包**：往 `assets/voice/drag_start/`、`assets/voice/drag_drop/`、`assets/voice/click/` 放入 `.wav` 或 `.mp3` 文件即可自动优先播放，清空目录则自动回退到内置轻柔合成音效。
- **Q 版立绘**：直接覆盖 `assets/pet_aemeath_sword.png` 或 `assets/pet_aemeath_blank.png`（建议透明底 PNG，角色尽量居中且脚部贴近画布底边，避免透明留白过大导致视觉悬空）。

---

## 2. 开机动画启动器

### 2.1 Antigravity 路径变更

`config.json` 中的 `antigravityPath` 会缓存首次找到的 `Antigravity.exe` 路径。若后续重装或迁移了安装目录，将该字段改为空字符串 `""`（或删除 `config.json`），下次启动会自动重新扫描默认目录与注册表。

### 2.2 快捷方式重建

如果移动了本仓库目录，或桌面快捷方式被覆盖/清理，重新执行一次即可恢复：

```powershell
powershell -ExecutionPolicy Bypass -File .\setup_shortcut.ps1
```

### 2.3 运行环境依赖

- 本项目为框架依赖构建（`net8.0-windows`），新电脑需安装 **.NET 8 Desktop Runtime (x64)** 与 **Edge WebView2 Runtime**。
- 如需分享给未安装 .NET 8 的设备，可改用自包含发布命令打包：

```powershell
dotnet publish .\Launcher\AemeathLauncher.csproj -c Release -r win-x64 --self-contained true
```

### 2.4 本地改代码重编译注意事项

由于桌宠在后台以 `AemeathLauncher.exe --pet` 持续运行，重新 `dotnet build` 前必须先结束进程，否则会因文件占用触发 `MSB3021`：

```powershell
Stop-Process -Name AemeathLauncher -Force -ErrorAction SilentlyContinue
dotnet build .\Launcher\AemeathLauncher.csproj -c Release
```

编译完成后，直接双击桌面 **Antigravity** 快捷方式即可重新拉起新版本桌宠（无需关闭正在运行的 Antigravity）。

---

## 3. 壁纸配置（动态 4K + 静态水彩）

- **4K 动态壁纸源文件**：来源为 Steam 创意工坊 `3661612752`（167.5 MB），未随 Git 仓库托管。换机或重装系统时需通过 Steam 创意工坊重新订阅下载，并在 Obsidian Prism 插件的壁纸栏重新导入。
- **插件更新保护**：Obsidian Prism 插件版本升级后，若发现背景过亮遮挡文字或暗房滤镜重置，按 [wallpaper/README.md](wallpaper/README.md) 中的深蓝星空推荐暗房参数重新套用即可。
- **静态水彩备选**：`assets/wallpaper_watercolor_elegant.jpg` 已纳入 Git 仓库备份，低功耗场景或无动态壁纸环境可直接切换使用。
