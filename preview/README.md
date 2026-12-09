# Aemeath Launcher 无头预览录制工具（`preview/`）

本目录提供**离线无外部下载依赖**的无头浏览器预览录制方案，直接复现 `Launcher/MainWindow.xaml.cs` 的虚拟宿主映射（`https://aemeath.local/` → `web/`、`https://aemeath-assets.local/` → `assets/`）、`config.json` 注入、`__PREVIEW_MODE__ = true` 与退场余弦淡出（`FADE_OUT`），供用户逐轮看片微调。

## 技术方案（本地探测已验证）

- **无头渲染**：本机 Google Chrome（`158.0.8127.108`）或 Microsoft Edge（`155.0.4283.62`），通过 Node.js `v24.21.0` 原生 `child_process.spawn` 使用 `--headless=new --no-sandbox --remote-debugging-pipe` 通信（零 TCP 端口占用、零 npm 第三方包）。
- **确定性时间轴采集**：通过 CDP `Page.addScriptToEvaluateOnNewDocument` 接管 `performance.now()` / `Date.now()` / `requestAnimationFrame`，按固定步长 `1000 / fps` 推进动画并逐帧 `Page.captureScreenshot`（PNG），保证 60fps 零掉帧。
- **视频合成**：本机未安装 `ffmpeg`，使用 Python 3.9 已安装的 `opencv-python`（`5.0.0`，`mp4v` 编码）输出恒定帧率 `.mp4`，并用 `Pillow`（`11.3.0`）按需输出循环 `.gif`（`2x` 抽帧 / 最大宽 `720px`）。

## 目录文件

- `record_preview.mjs`：无头录制主脚本（CDP 虚拟主机拦截 + 确定性帧步进 + 调起编码）。
- `encode_video.py`：PNG 序列合成 `.mp4` / `.gif` 脚本。
- `output/`：实测产出目录（默认 1280×720, 60fps, 7.40s, 444 帧）：
  - `output/preview_latest.mp4`（1280×720, 60fps, 7.40s, 444 帧, ~5.23 MB）
  - `output/preview_latest.gif`（720×405, 30fps, ~11.55 MB）
  - `output/keyframes/`（12 张关键节点帧：`0.20s`、`1.25s`、`2.15s`、`2.85s`、`3.40s`、`4.05s`、`4.55s`、`4.95s`、`5.45s`、`6.15s`、`6.55s`、`7.05s`）

## 常用命令

```powershell
# 默认 1280x720 @ 60fps, 7.4s
node .\preview\record_preview.mjs

# 同时输出 MP4 + GIF + 12 张关键帧
node .\preview\record_preview.mjs `
  --width 1280 --height 720 --fps 60 --duration 7.4 `
  --out .\preview\output\preview_latest.mp4 `
  --gif .\preview\output\preview_latest.gif `
  --keyframes-dir .\preview\output\keyframes

# 1080p 高清录制（约需 2.5~3 分钟）
node .\preview\record_preview.mjs --width 1920 --height 1080 --fps 60
```

## 当前已知限制

1. **无音轨**：受虚拟时钟逐帧截图机制与本机缺少 `ffmpeg` 限制，当前 `.mp4`/`.gif` 为纯画面无音频预览；`boot.mp3` 与 Web Audio 合成音效需在实机窗口或后续引入 `ffmpeg` 时混流。
2. **MP4 编码格式**：当前使用 OpenCV `mp4v`（MPEG-4 Part 2，因本机缺 `openh264-2.5.0-win64.dll` 与 `ffmpeg`，未启用 H.264 `avc1`）。Windows 媒体播放器 / VLC / PotPlayer 可直接播放；部分网页/社交软件内置播放器若仅支持 H.264，可直接发送同目录下的 `.gif`（或后续补装 `ffmpeg` 转码）。
3. **素材加载校验**：已内置检查 `assets/intro_grass.png`、`assets/title_calligraphy.png`、`assets/outro_watercolor.jpg` 全部加载成功（`#title-fallback` 与兜底图均隐藏）；如需加配音频可往 `assets/boot.mp3` 放入实机音频。
4. **耗时**：1280×720 @ 60fps（444 帧）全流程约 128 秒（其中浏览器截图 ~107.7 秒）；快速预览调优可加 `--fps 30` 缩短约一半耗时。
