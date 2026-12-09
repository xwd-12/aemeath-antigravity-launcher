/**
 * 《鸣潮》爱弥斯「赠予雪中的你」Windows 开机动画核心编排引擎（V6 · 精简双幕 · 纸飞机归手 · ~7.8s）
 *
 * 0.00s - 3.60s：第一幕 · 扩景草地特写拉远 → 暖阳转冷 → 手写雪花招牌字（原样保留）
 * 3.60s - 5.42s：核心转场 · 原画纸飞机苏醒起飞 → 3D 压坡度优雅掠过天际并借星尘气流羽化揭开原色 4K 星空
 *               → 柔和回旋滑翔、尺寸与色彩无缝衔接原画纸飞机 → 减速精准落回爱弥斯指尖 + 指尖星芒微涟漪
 * 5.42s - 7.80s：第二幕 · 原汁原味 4K 星夜爱弥斯 + 反重力上升星尘 + 右下留白 Bon voyage. + 晨雾淡出进软件
 */

(function () {
  "use strict";

  const DEFAULT_CONFIG = {
    maxWaitSeconds: 10.0,
    showSubBlessing: true,
    cropBottomPercent: {
      intro_grass: 0,
      hero_mecha: 18,
      outro_watercolor: 28,
    },
    blessingPos: {
      xPercent: 80,
      yPercent: 86,
    },
    audio: {
      mute: false,
      volume: 0.72,
    },
  };

  const config = mergeConfig(DEFAULT_CONFIG, window.__LAUNCHER_CONFIG__ || {});
  const maxWaitSecRaw = Number(config.maxWaitSeconds);
  config.maxWaitSeconds = Number.isFinite(maxWaitSecRaw) ? Math.max(7.6, maxWaitSecRaw) : 10.0;
  const isPreview = Boolean(window.__PREVIEW_MODE__);

  function postToHost(msg) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(msg);
    }
  }

  function mergeConfig(base, ext) {
    return {
      ...base,
      ...ext,
      cropBottomPercent: { ...base.cropBottomPercent, ...(ext.cropBottomPercent || {}) },
      blessingPos: { ...base.blessingPos, ...(ext.blessingPos || {}) },
      audio: { ...base.audio, ...(ext.audio || {}) },
    };
  }

  // =========================================================================
  // 数学缓动与贝塞尔曲线工具
  // =========================================================================
  function clamp01(v) {
    return Math.max(0, Math.min(1, v));
  }

  function lerp(a, b, t) {
    return a + (b - a) * t;
  }

  function smoothstep(edge0, edge1, x) {
    const t = clamp01((x - edge0) / (edge1 - edge0));
    return t * t * (3 - 2 * t);
  }

  function easeOutCubic(x) {
    const t = clamp01(x);
    return 1 - Math.pow(1 - t, 3);
  }

  function easeInOutCubic(x) {
    const t = clamp01(x);
    return t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
  }

  function easeInOutSine(x) {
    return -(Math.cos(Math.PI * clamp01(x)) - 1) / 2;
  }

  function easeOutQuart(x) {
    const t = clamp01(x);
    return 1 - Math.pow(1 - t, 4);
  }

  function cubicBezier(p1x, p1y, p2x, p2y, t) {
    const cx = 3 * p1x;
    const bx = 3 * (p2x - p1x) - cx;
    const ax = 1 - cx - bx;
    const cy = 3 * p1y;
    const by = 3 * (p2y - p1y) - cy;
    const ay = 1 - cy - by;

    let u = clamp01(t);
    for (let i = 0; i < 5; i++) {
      const x = ((ax * u + bx) * u + cx) * u - t;
      const dx = (3 * ax * u + 2 * bx) * u + cx;
      if (Math.abs(x) < 1e-4 || Math.abs(dx) < 1e-5) break;
      u -= x / dx;
    }
    u = clamp01(u);
    return ((ay * u + by) * u + cy) * u;
  }

  function evalCubicBezier(p0, p1, p2, p3, u) {
    const inv = 1 - u;
    const inv2 = inv * inv;
    const u2 = u * u;
    return {
      x: inv2 * inv * p0.x + 3 * inv2 * u * p1.x + 3 * inv * u2 * p2.x + u2 * u * p3.x,
      y: inv2 * inv * p0.y + 3 * inv2 * u * p1.y + 3 * inv * u2 * p2.y + u2 * u * p3.y,
    };
  }

  function tanCubicBezier(p0, p1, p2, p3, u) {
    const inv = 1 - u;
    return {
      x: 3 * inv * inv * (p1.x - p0.x) + 6 * inv * u * (p2.x - p1.x) + 3 * u * u * (p3.x - p2.x),
      y: 3 * inv * inv * (p1.y - p0.y) + 6 * inv * u * (p2.y - p1.y) + 3 * u * u * (p3.y - p2.y),
    };
  }

  function clampCamera(tx, ty, scale, w, h) {
    const maxX = Math.max(0, 0.5 * (scale - 1) * w - 2);
    const maxY = Math.max(0, 0.5 * (scale - 1) * h - 2);
    return {
      tx: Math.max(-maxX, Math.min(maxX, tx)),
      ty: Math.max(-maxY, Math.min(maxY, ty)),
    };
  }

  function mixRgb(c1, c2, t) {
    const k = clamp01(t);
    return [
      Math.round(lerp(c1[0], c2[0], k)),
      Math.round(lerp(c1[1], c2[1], k)),
      Math.round(lerp(c1[2], c2[2], k)),
    ];
  }

  // =========================================================================
  // DOM 引用与图像素材
  // =========================================================================
  const stageRoot = document.getElementById("stage-root");
  const act1Layer = document.getElementById("act1-layer");
  const act1CoolVeil = document.getElementById("act1-cool-veil");
  const introCropBox = document.getElementById("intro-crop-box");
  const imgIntro = document.getElementById("img-intro");
  const imgIntroPatch = document.getElementById("img-intro-patch");
  const fallbackIntro = document.getElementById("fallback-intro");

  const imgTitle = document.getElementById("img-title");
  const titleFallback = document.getElementById("title-fallback");
  const act1Subtitle = document.getElementById("act1-subtitle");

  const act2Layer = document.getElementById("act2-layer");
  const act2Camera = document.getElementById("act2-camera");
  const imgStarry = document.getElementById("img-starry");
  const imgStarryPatch = document.getElementById("img-starry-patch");
  const fallbackStarry = document.getElementById("fallback-starry");

  const blessingBox = document.getElementById("blessing-box");
  const blessingMain = document.getElementById("blessing-main");
  const blessingSub = document.getElementById("blessing-sub");

  const fxCanvas = document.getElementById("fx-canvas");
  const fxCtx = fxCanvas.getContext("2d");
  const paperGrainEl = document.getElementById("paper-grain");

  let activeTitleEl = imgTitle;
  let usingTitleImage = true;

  // 第一幕原画草地纸飞机 & 第二幕星夜原画指尖纸飞机（精确提取自两张原图）
  const introPlaneImg = new Image();
  let introPlaneLoaded = false;
  const starryPlaneImg = new Image();
  let starryPlaneLoaded = false;

  // 星夜原图中纸飞机和食指指尖的精确归一化坐标（来自 2560x1440 starry_night.jpg）
  const STARRY_PLANE = {
    centerX: 0.21699,
    centerY: 0.43819,
    normW: 0.20898,
    normH: 0.13333,
    fingertipX: 0.2685,
    fingertipY: 0.4535,
    // 原画纸飞机机头朝向左下方（约 163.5°）
    naturalAngleRad: 2.853,
  };

  // 第二幕当前摄像机状态（供纸飞机精准锁位指尖实时换算屏幕坐标）
  const act2CamState = { scale: 1.055, tx: 0, ty: 0 };

  function starryNormToScreen(nx, ny, w, h) {
    return {
      x: w * 0.5 + (nx - 0.5) * w * act2CamState.scale + act2CamState.tx,
      y: h * 0.5 + (ny - 0.5) * h * act2CamState.scale + act2CamState.ty,
    };
  }

  // =========================================================================
  // 静态布局与离线水彩纸纹生成
  // =========================================================================
  function applyStaticLayoutConfig() {
    const p = Math.max(0, Math.min(45, Number(config.cropBottomPercent.intro_grass) || 0));
    introCropBox.style.height = `${(100 / (1 - p / 100)).toFixed(3)}%`;
    introCropBox.style.transformOrigin = "64% 58%";

    blessingBox.style.left = `${config.blessingPos.xPercent}%`;
    blessingBox.style.top = `${config.blessingPos.yPercent}%`;
    if (!config.showSubBlessing) {
      blessingSub.classList.add("hidden");
    }
  }

  function buildPaperTexture() {
    const size = 384;
    const c = document.createElement("canvas");
    c.width = size;
    c.height = size;
    const ctx = c.getContext("2d");

    const coarseSize = size / 3;
    const coarse = document.createElement("canvas");
    coarse.width = coarseSize;
    coarse.height = coarseSize;
    const cctx = coarse.getContext("2d");
    const cImg = cctx.createImageData(coarseSize, coarseSize);
    const cd = cImg.data;
    for (let i = 0; i < cd.length; i += 4) {
      const n = 128 + Math.floor((Math.random() - 0.5) * 30);
      cd[i] = Math.min(255, n + 2);
      cd[i + 1] = Math.max(0, n - 1);
      cd[i + 2] = n;
      cd[i + 3] = 255;
    }
    cctx.putImageData(cImg, 0, 0);

    ctx.imageSmoothingEnabled = true;
    ctx.drawImage(coarse, 0, 0, size, size);

    const fineImg = ctx.getImageData(0, 0, size, size);
    const fd = fineImg.data;
    for (let i = 0; i < fd.length; i += 4) {
      const jitter = (Math.random() - 0.5) * 14;
      fd[i] = Math.max(0, Math.min(255, fd[i] + jitter));
      fd[i + 1] = Math.max(0, Math.min(255, fd[i + 1] + jitter));
      fd[i + 2] = Math.max(0, Math.min(255, fd[i + 2] + jitter));
    }
    ctx.putImageData(fineImg, 0, 0);
    paperGrainEl.style.backgroundImage = `url(${c.toDataURL("image/png")})`;
  }

  function preloadAssetImage(url, imgEl, fallbackEl, onFallback) {
    return new Promise((resolve) => {
      const probe = new Image();
      probe.crossOrigin = "anonymous";
      probe.onload = () => {
        if (imgEl) {
          imgEl.crossOrigin = "anonymous";
          imgEl.src = url;
        }
        resolve(true);
      };
      probe.onerror = () => {
        if (imgEl) imgEl.classList.add("hidden");
        if (onFallback) {
          onFallback(fallbackEl);
        } else if (fallbackEl) {
          fallbackEl.classList.remove("hidden");
        }
        resolve(false);
      };
      probe.src = url;
    });
  }

  function preloadCanvasSprite(imgObj, url, onLoaded) {
    return new Promise((resolve) => {
      imgObj.crossOrigin = "anonymous";
      imgObj.onload = () => {
        onLoaded(true);
        resolve(true);
      };
      imgObj.onerror = () => {
        onLoaded(false);
        resolve(false);
      };
      imgObj.src = url;
    });
  }

  // =========================================================================
  // 双轨自适应音效引擎（外挂 assets/boot.mp3 优先，否则纯 Web Audio API 温润配音）
  // =========================================================================
  class AdaptiveAudioEngine {
    constructor(audioCfg) {
      this.mute = Boolean(audioCfg.mute);
      const rawVol = Number(audioCfg.volume);
      this.volume = Number.isFinite(rawVol) ? Math.max(0, Math.min(1, rawVol)) : 0.72;
      this.ctx = null;
      this.masterGain = null;
      this.mp3Buffer = null;
      this.mp3Source = null;
      this.useMp3 = false;
      this.cues = new Set();
    }

    async prepare() {
      if (this.mute || this.volume <= 0) return;
      const AudioCtx = window.AudioContext || window.webkitAudioContext;
      if (!AudioCtx) return;

      this.ctx = new AudioCtx();
      this.masterGain = this.ctx.createGain();
      this.masterGain.gain.setValueAtTime(0.0001, this.ctx.currentTime);
      this.masterGain.connect(this.ctx.destination);

      if (this.ctx.state === "suspended") {
        this.ctx.resume().catch(() => {});
      }

      try {
        const res = await fetch("https://aemeath-assets.local/boot.mp3");
        if (res.ok) {
          const buf = await res.arrayBuffer();
          this.mp3Buffer = await this.ctx.decodeAudioData(buf);
          this.useMp3 = true;
        }
      } catch {
        this.useMp3 = false;
      }
    }

    start() {
      if (this.mute || this.volume <= 0 || !this.ctx || !this.masterGain) return;
      try {
        if (this.ctx.state === "suspended") {
          this.ctx.resume().catch(() => {});
        }
        const now = this.ctx.currentTime;
        const rampSec = this.useMp3 ? 0.04 : 0.22;
        this.masterGain.gain.cancelScheduledValues(now);
        this.masterGain.gain.setValueAtTime(0.0001, now);
        this.masterGain.gain.linearRampToValueAtTime(this.volume, now + rampSec);

        if (this.useMp3 && this.mp3Buffer) {
          this.mp3Source = this.ctx.createBufferSource();
          this.mp3Source.buffer = this.mp3Buffer;
          this.mp3Source.connect(this.masterGain);
          this.mp3Source.start(now);
        } else {
          this.playWindAmbience(now);
        }
      } catch {
        // 音频异常不阻塞主循环
      }
    }

    fadeOut(durationSec) {
      if (this.mute || !this.ctx || !this.masterGain) return;
      const now = this.ctx.currentTime;
      this.masterGain.gain.cancelScheduledValues(now);
      this.masterGain.gain.setValueAtTime(Math.max(0.0001, this.masterGain.gain.value), now);
      this.masterGain.gain.linearRampToValueAtTime(0.0001, now + durationSec);
    }

    triggerCue(name) {
      if (this.mute || this.useMp3 || !this.ctx || this.cues.has(name)) return;
      this.cues.add(name);
      const now = this.ctx.currentTime;

      if (name === "planeGlide") this.playPlaneGlide(now);
      else if (name === "planeCatch") this.playPlaneCatchChime(now);
      else if (name === "blessingChord") this.playBlessingChord(now);
    }

    createNoiseBuffer(durationSec) {
      const len = Math.floor(this.ctx.sampleRate * durationSec);
      const buffer = this.ctx.createBuffer(1, len, this.ctx.sampleRate);
      const ch = buffer.getChannelData(0);
      let lastOut = 0;
      for (let i = 0; i < len; i++) {
        const white = Math.random() * 2 - 1;
        ch[i] = (lastOut + 0.03 * white) / 1.03;
        lastOut = ch[i];
      }
      return buffer;
    }

    playWindAmbience(startTime) {
      const src = this.ctx.createBufferSource();
      src.buffer = this.createNoiseBuffer(8.4);

      const filter = this.ctx.createBiquadFilter();
      filter.type = "bandpass";
      filter.frequency.setValueAtTime(340, startTime);
      filter.frequency.linearRampToValueAtTime(520, startTime + 3.2);
      filter.frequency.linearRampToValueAtTime(380, startTime + 5.4);
      filter.frequency.linearRampToValueAtTime(280, startTime + 8.0);
      filter.Q.value = 1.4;

      const g = this.ctx.createGain();
      g.gain.setValueAtTime(0.001, startTime);
      g.gain.linearRampToValueAtTime(0.11, startTime + 0.8);
      g.gain.linearRampToValueAtTime(0.075, startTime + 5.2);
      g.gain.linearRampToValueAtTime(0.04, startTime + 7.2);
      g.gain.linearRampToValueAtTime(0.0005, startTime + 8.2);

      src.connect(filter);
      filter.connect(g);
      g.connect(this.masterGain);
      src.start(startTime);
    }

    playPlaneGlide(startTime) {
      // 3.62s：轻盈纸翼掠过微风与柔和上升星辉气声
      const src = this.ctx.createBufferSource();
      src.buffer = this.createNoiseBuffer(1.75);

      const filter = this.ctx.createBiquadFilter();
      filter.type = "bandpass";
      filter.frequency.setValueAtTime(480, startTime);
      filter.frequency.exponentialRampToValueAtTime(1650, startTime + 0.72);
      filter.frequency.exponentialRampToValueAtTime(640, startTime + 1.65);
      filter.Q.value = 1.9;

      const g = this.ctx.createGain();
      g.gain.setValueAtTime(0.001, startTime);
      g.gain.linearRampToValueAtTime(0.14, startTime + 0.58);
      g.gain.exponentialRampToValueAtTime(0.001, startTime + 1.70);

      src.connect(filter);
      filter.connect(g);
      g.connect(this.masterGain);
      src.start(startTime);
    }

    playPlaneCatchChime(startTime) {
      // 5.38s：纸飞机落回指尖的清透空灵星芒双音风铃
      const notes = [
        { f: 1174.66, delay: 0.0, amp: 0.042, dur: 1.8 },   // D6
        { f: 1760.0, delay: 0.065, amp: 0.032, dur: 1.6 },  // A6
        { f: 2349.32, delay: 0.14, amp: 0.020, dur: 1.4 },  // D7
      ];
      notes.forEach(({ f, delay, amp, dur }) => {
        const t = startTime + delay;
        const osc = this.ctx.createOscillator();
        const g = this.ctx.createGain();
        osc.type = "sine";
        osc.frequency.setValueAtTime(f, t);
        g.gain.setValueAtTime(0.0004, t);
        g.gain.linearRampToValueAtTime(amp, t + 0.025);
        g.gain.exponentialRampToValueAtTime(0.0003, t + dur);
        osc.connect(g);
        g.connect(this.masterGain);
        osc.start(t);
        osc.stop(t + dur + 0.05);
      });
    }

    playBlessingChord(startTime) {
      // 5.72s：Bon voyage. 温暖空灵收尾和弦
      const notes = [349.23, 440.0, 523.25, 659.25];
      notes.forEach((f, i) => {
        const t = startTime + i * 0.085;
        const osc = this.ctx.createOscillator();
        const g = this.ctx.createGain();
        osc.type = "sine";
        osc.frequency.setValueAtTime(f, t);
        g.gain.setValueAtTime(0.0005, t);
        g.gain.linearRampToValueAtTime(0.044, t + 0.08);
        g.gain.exponentialRampToValueAtTime(0.0004, t + 2.0);
        osc.connect(g);
        g.connect(this.masterGain);
        osc.start(t);
        osc.stop(t + 2.05);
      });
    }
  }

  // =========================================================================
  // 真实 3D 透视折纸飞机渲染器（四面立体折叠 + 柔和阴影光照 + 色彩随星空平滑过渡）
  // =========================================================================
  // 纤细修长的真实 3D 透视折纸飞机（与星夜原图里修长锐利的纸飞机比例完全一致）
  const ORIGAMI_VERTS = [
    [1.08, 0.0, 0.02],     // 0: 尖锐机头
    [-0.90, -0.52, 0.09],  // 1: 左翼后尖（修长翼展，绝不笨重）
    [-0.90, 0.52, 0.09],   // 2: 右翼后尖
    [-0.78, -0.11, 0.04],  // 3: 左折痕内角
    [-0.78, 0.11, 0.04],   // 4: 右折痕内角
    [-0.68, 0.0, -0.21],   // 5: 底部龙骨尾角
  ];

  const ORIGAMI_FACES = [
    { idx: [0, 1, 3], kind: "wing" },
    { idx: [0, 4, 2], kind: "wing" },
    { idx: [0, 3, 5], kind: "keel" },
    { idx: [0, 5, 4], kind: "keel" },
  ];

  function rotate3D(v, yaw, pitch, roll) {
    let [x, y, z] = v;
    // 1. Roll (绕机头轴 X 压坡度翻滚)
    const cr = Math.cos(roll);
    const sr = Math.sin(roll);
    let y1 = y * cr - z * sr;
    let z1 = y * sr + z * cr;
    // 2. Pitch (绕翼展轴 Y 抬头/俯冲)
    const cp = Math.cos(pitch);
    const sp = Math.sin(pitch);
    let x2 = x * cp + z1 * sp;
    let z2 = -x * sp + z1 * cp;
    // 3. Yaw (绕屏幕法线 Z 偏航对齐航迹)
    const cy = Math.cos(yaw);
    const sy = Math.sin(yaw);
    let x3 = x2 * cy - y1 * sy;
    let y3 = x2 * sy + y1 * cy;
    return [x3, y3, z2];
  }

  function drawOrigamiPlane3D(ctx, x, y, halfLenPx, yaw, pitch, roll, coolBlend, alpha) {
    if (alpha <= 0.005) return;

    // 色彩随草地暖白 → 星夜银蓝珍珠白平滑衔接，与最终星夜原图手里的纸飞机色彩一致！
    const litCol = mixRgb([255, 249, 250], [234, 241, 252], coolBlend);
    const midCol = mixRgb([244, 232, 238], [176, 189, 218], coolBlend);
    const shdCol = mixRgb([214, 198, 212], [132, 146, 184], coolBlend);
    const edgeCol = mixRgb([186, 162, 178], [86, 96, 138], coolBlend);

    // 柔和右上主光方向
    const lx = 0.28;
    const ly = -0.62;
    const lz = 0.73;

    const persp = 4.2;
    const proj = ORIGAMI_VERTS.map((v) => {
      const r = rotate3D(v, yaw, pitch, roll);
      const depth = persp / (persp - r[2] * 0.65);
      return {
        x: x + r[0] * halfLenPx * depth,
        y: y + r[1] * halfLenPx * depth,
        z: r[2],
        r,
      };
    });

    // 画家算法按面中心深度排序
    const sorted = ORIGAMI_FACES.map((face) => {
      const p0 = proj[face.idx[0]];
      const p1 = proj[face.idx[1]];
      const p2 = proj[face.idx[2]];
      const avgZ = (p0.z + p1.z + p2.z) / 3;

      const ux = p1.r[0] - p0.r[0];
      const uy = p1.r[1] - p0.r[1];
      const uz = p1.r[2] - p0.r[2];
      const vx = p2.r[0] - p0.r[0];
      const vy = p2.r[1] - p0.r[1];
      const vz = p2.r[2] - p0.r[2];
      let nx = uy * vz - uz * vy;
      let ny = uz * vx - ux * vz;
      let nz = ux * vy - uy * vx;
      const nLen = Math.hypot(nx, ny, nz) || 1;
      nx /= nLen;
      ny /= nLen;
      nz /= nLen;
      // 双面法线朝向观察者 (+Z) 便于一致漫反射计算
      if (nz < 0) {
        nx = -nx;
        ny = -ny;
        nz = -nz;
      }
      const ndotl = clamp01(nx * lx + ny * ly + nz * lz);
      return { p0, p1, p2, avgZ, ndotl, kind: face.kind };
    }).sort((a, b) => a.avgZ - b.avgZ);

    ctx.save();
    ctx.globalAlpha = alpha;
    ctx.lineJoin = "round";
    ctx.lineCap = "round";

    // 极轻柔外缘星辉晕
    ctx.shadowBlur = lerp(6, 14, coolBlend);
    ctx.shadowColor = coolBlend > 0.4 ? "rgba(196, 222, 255, 0.52)" : "rgba(255, 224, 236, 0.45)";

    for (const f of sorted) {
      let col;
      if (f.kind === "wing") {
        col = f.ndotl > 0.48
          ? mixRgb(midCol, litCol, (f.ndotl - 0.48) / 0.52)
          : mixRgb(shdCol, midCol, f.ndotl / 0.48);
      } else {
        col = mixRgb(shdCol, litCol, f.ndotl * 0.65);
      }

      ctx.fillStyle = `rgb(${col[0]}, ${col[1]}, ${col[2]})`;
      ctx.strokeStyle = `rgba(${edgeCol[0]}, ${edgeCol[1]}, ${edgeCol[2]}, 0.58)`;
      ctx.lineWidth = 1.15;

      ctx.beginPath();
      ctx.moveTo(f.p0.x, f.p0.y);
      ctx.lineTo(f.p1.x, f.p1.y);
      ctx.lineTo(f.p2.x, f.p2.y);
      ctx.closePath();
      ctx.fill();
      ctx.stroke();
    }

    // 机脊高光亮线，提升折纸立体锐度
    ctx.shadowBlur = 0;
    ctx.strokeStyle = `rgba(255, 252, 255, ${(0.72 * alpha).toFixed(3)})`;
    ctx.lineWidth = 1.05;
    ctx.beginPath();
    ctx.moveTo(proj[0].x, proj[0].y);
    ctx.lineTo(proj[3].x, proj[3].y);
    ctx.moveTo(proj[0].x, proj[0].y);
    ctx.lineTo(proj[4].x, proj[4].y);
    ctx.stroke();

    ctx.restore();
  }

  // =========================================================================
  // 一镜到底电影级特效画布：
  // 1) 三层景深物理雪尘 + 星空反重力微尘
  // 2) 第一幕手写标题六角雪花装饰
  // 3) 核心主角：纸飞机起飞 → 3D 优雅回旋 + 星尘气流丝带 → 精准落回爱弥斯指尖 + 指尖星芒微涟漪
  // =========================================================================
  class CinematicFxSystem {
    constructor(canvas, ctx) {
      this.canvas = canvas;
      this.ctx = ctx;
      this.w = window.innerWidth;
      this.h = window.innerHeight;
      this.dpr = Math.min(window.devicePixelRatio || 1, 2);

      this.particles = [];
      this.titleSnowflakes = [];
      this.trailMotes = [];
      this.catchMotes = [];
      this.catchSpawned = false;
      this.lastTrailSpawn = 0;

      this.initParticles();
      this.initTitleSnowflakes();
    }

    resize() {
      this.w = window.innerWidth;
      this.h = window.innerHeight;
      this.dpr = Math.min(window.devicePixelRatio || 1, 2);
      this.canvas.width = Math.floor(this.w * this.dpr);
      this.canvas.height = Math.floor(this.h * this.dpr);
      this.ctx.setTransform(this.dpr, 0, 0, this.dpr, 0, 0);
    }

    initParticles() {
      this.particles = [];
      for (let i = 0; i < 58; i++) this.particles.push(this.createParticle(0));
      for (let i = 0; i < 38; i++) this.particles.push(this.createParticle(1));
      for (let i = 0; i < 6; i++) this.particles.push(this.createParticle(2));
    }

    createParticle(layer) {
      const rRoll = Math.random();
      const tone = rRoll < 0.56 ? "white" : rRoll < 0.80 ? "pink" : "ice";
      const speedMult = layer === 0 ? 1.0 : layer === 1 ? 1.55 : 2.3;
      return {
        layer,
        tone,
        x: Math.random() * this.w,
        y: Math.random() * this.h,
        vx: (6 + Math.random() * 10) * speedMult,
        vy: (13 + Math.random() * 13) * speedMult,
        radius:
          layer === 0
            ? 0.9 + Math.random() * 1.2
            : layer === 1
            ? 1.8 + Math.random() * 2.0
            : 15 + Math.random() * 22,
        alpha:
          layer === 0
            ? 0.24 + Math.random() * 0.26
            : layer === 1
            ? 0.42 + Math.random() * 0.34
            : 0.08 + Math.random() * 0.09,
        phase: Math.random() * Math.PI * 2,
        wobbleFreq: 0.5 + Math.random() * 0.85,
      };
    }

    initTitleSnowflakes() {
      this.titleSnowflakes = [
        { rx: -0.34, ry: 0.02, size: 15, rotSpeed: 0.22, phase: 0.2, pink: false },
        { rx: -0.24, ry: -0.10, size: 10, rotSpeed: -0.28, phase: 1.1, pink: true },
        { rx: 0.13, ry: -0.12, size: 11, rotSpeed: 0.25, phase: 2.3, pink: true },
        { rx: 0.32, ry: -0.01, size: 16, rotSpeed: -0.20, phase: 0.8, pink: false },
        { rx: 0.37, ry: 0.05, size: 8, rotSpeed: 0.34, phase: 3.1, pink: true },
        { rx: -0.29, ry: 0.11, size: 8, rotSpeed: -0.30, phase: 1.9, pink: false },
        { rx: 0.24, ry: 0.11, size: 9, rotSpeed: 0.26, phase: 2.7, pink: false },
      ];
    }

    /**
     * 计算核心纸飞机两段连贯空气动力学路径（3.60s - 5.42s）：
     * - 段 A (3.60s - 4.46s)：从草地左上 (0.291, 0.230) 优雅起飞 → 顺时针划过高空 (0.56, 0.14) → 掠至右侧星空 (0.85, 0.34)
     * - 段 B (4.46s - 5.42s)：在右侧明亮星空中压坡度回旋 (0.85, 0.34) → (0.76, 0.50) → 沿她发丝与手臂方向 (0.38, 0.35)
     *                         → 减速抬头滑翔，精准以 +163.5° 切线落回她伸出的食指指尖 (STARRY_PLANE 实时屏幕坐标)！
     * 绝不遮挡她的脸部 (0.66, 0.24)，尺寸始终克制自然（14%w → 13.5%w → 20.9%w*camScale，无缝衔接原画大小）。
     */
    computeFlightState(t) {
      const w = this.w;
      const h = this.h;

      // 实时换算第二幕星夜原图中纸飞机的精确屏幕中心与尺寸（随摄像机呼吸严丝合缝）
      const target = starryNormToScreen(STARRY_PLANE.centerX, STARRY_PLANE.centerY, w, h);
      const targetW = w * STARRY_PLANE.normW * act2CamState.scale;
      const targetH = h * STARRY_PLANE.normH * act2CamState.scale;

      // 段 A 端点（草地起飞 → 右侧星空回旋点）
      const A0 = { x: w * 0.2909, y: h * 0.2295 };
      const A1 = { x: w * 0.44, y: h * 0.13 };
      const A2 = { x: w * 0.78, y: h * 0.15 };
      const A3 = { x: w * 0.855, y: h * 0.345 };

      // 段 B 端点（右侧星空回旋点 → 精准沿 +163.5° 切线落入她指尖）
      // B1 与 A2->A3 保持 C1 切线连续，确保回旋丝滑零折角！
      const B0 = A3;
      const B1 = { x: w * 0.905, y: h * 0.485 };
      // B2 位于 target 反航迹方向（+16%w, -8.8%h），确保抵达 u=1 时切线精准对齐原画纸飞机倾角！
      const B2 = { x: target.x + w * 0.185, y: target.y - h * 0.095 };
      const B3 = target;

      const tSplit = 4.46;
      let pos, tan, phase, roll, pitch, halfLenPx, coolBlend;

      if (t <= tSplit) {
        const p = clamp01((t - 3.60) / (tSplit - 3.60));
        // 起飞柔和加速，掠过右侧高空保持灵动速度
        const u = cubicBezier(0.32, 0.04, 0.42, 1.0, p);
        pos = evalCubicBezier(A0, A1, A2, A3, u);
        tan = tanCubicBezier(A0, A1, A2, A3, u);
        phase = "outbound";
        // 顺时针弯转时自然向右压坡度，入右侧大弯道时坡度加深（呈现迷人 3D 机翼翻面）
        roll = lerp(-0.22, 0.96, easeInOutSine(p));
        pitch = lerp(-0.18, 0.06, p);
        // 尺寸克制优雅：与草地原画和最终原画保持同一纤细尺度
        halfLenPx = w * lerp(0.068, 0.078, p);
        coolBlend = smoothstep(3.85, 4.45, t);
      } else {
        const p = clamp01((t - tSplit) / (5.42 - tSplit));
        // 更舒缓均匀的回旋滑翔减速曲线：中段清晰可见在星空中滑翔，末尾柔和失重稳稳落手
        const u = cubicBezier(0.28, 0.36, 0.28, 1.0, p);
        pos = evalCubicBezier(B0, B1, B2, B3, u);
        tan = tanCubicBezier(B0, B1, B2, B3, u);
        phase = "return";
        // 从右侧优雅压坡度回正到与星夜原画纸飞机几乎重合的修长侧视角（roll ≈ -0.62）
        roll = lerp(0.96, -0.64, easeInOutCubic(clamp01(p / 0.45)));
        pitch = lerp(0.08, -0.10, easeOutCubic(p));
        halfLenPx = lerp(w * 0.078, targetW * 0.48, easeInOutSine(p));
        coolBlend = 1.0;
      }

      const angle = Math.atan2(tan.y, tan.x);
      return {
        x: pos.x,
        y: pos.y,
        angle,
        roll,
        pitch,
        halfLenPx,
        coolBlend,
        phase,
        targetW,
        targetH,
        pAll: clamp01((t - 3.60) / (5.42 - 3.60)),
      };
    }

    update(dt, t) {
      // 全局风场与反重力切换：
      // - 草地阶段轻轻斜落
      // - 纸飞机掠过时顺着飞翔方向掀起轻柔微风
      // - 进入星夜后自然过渡为反重力向上缓飘
      let windX = 0;
      let velYScale = 1.0;

      if (t >= 3.65 && t < 4.55) {
        const gust = Math.sin(clamp01((t - 3.65) / 0.90) * Math.PI);
        windX = gust * 140;
        velYScale = 0.72;
      } else if (t >= 4.55 && t < 5.45) {
        // 纸飞机回旋向左飞向她指尖时，带起一丝轻柔向左的星风
        const retP = clamp01((t - 4.55) / 0.90);
        windX = -Math.sin(retP * Math.PI) * 95;
        velYScale = lerp(0.45, -0.35, retP);
      } else if (t >= 5.45) {
        // 接住纸飞机后：静谧反重力星尘向上缓飘
        const antiP = smoothstep(5.45, 6.05, t);
        windX = lerp(0, 14, antiP);
        velYScale = lerp(-0.35, -0.76, antiP);
      }

      for (const p of this.particles) {
        const layerWind = p.layer === 0 ? 0.35 : p.layer === 1 ? 0.85 : 1.5;
        const wobble = Math.sin(t * p.wobbleFreq + p.phase) * (p.layer === 2 ? 12 : 6);
        p.x += (p.vx + windX * layerWind + wobble) * dt;
        p.y += p.vy * velYScale * dt;

        const pad = p.radius + 24;
        if (p.x > this.w + pad) p.x = -pad;
        if (p.x < -pad) p.x = this.w + pad;
        if (p.y > this.h + pad) p.y = -pad;
        if (p.y < -pad) p.y = this.h + pad;
      }

      // 纸飞机尾迹微细星尘粒（3.68s - 5.36s）
      if (t >= 3.68 && t <= 5.36 && t - this.lastTrailSpawn >= 0.022) {
        this.lastTrailSpawn = t;
        const fs = this.computeFlightState(t);
        const tailX = fs.x - Math.cos(fs.angle) * fs.halfLenPx * 0.75;
        const tailY = fs.y - Math.sin(fs.angle) * fs.halfLenPx * 0.75;
        for (let k = 0; k < 2; k++) {
          this.trailMotes.push({
            x: tailX + (Math.random() - 0.5) * 10,
            y: tailY + (Math.random() - 0.5) * 10,
            vx: -Math.cos(fs.angle) * (12 + Math.random() * 16) + (Math.random() - 0.5) * 14,
            vy: -Math.sin(fs.angle) * (12 + Math.random() * 16) - 6 - Math.random() * 12,
            r: 0.9 + Math.random() * 1.7,
            age: 0,
            life: 0.65 + Math.random() * 0.50,
            tone: Math.random() < 0.45 ? "white" : Math.random() < 0.72 ? "ice" : "pink",
          });
        }
      }

      for (let i = this.trailMotes.length - 1; i >= 0; i--) {
        const m = this.trailMotes[i];
        m.age += dt;
        m.x += m.vx * dt;
        m.y += m.vy * dt;
        if (m.age >= m.life) this.trailMotes.splice(i, 1);
      }

      // 5.40s 接机瞬间：在指尖轻盈绽放 10 颗上升微星尘（克制唯美，绝不浮夸）
      if (t >= 5.40 && !this.catchSpawned) {
        this.catchSpawned = true;
        const tip = starryNormToScreen(STARRY_PLANE.fingertipX, STARRY_PLANE.fingertipY, this.w, this.h);
        for (let i = 0; i < 12; i++) {
          const ang = (i / 12) * Math.PI * 2 + (Math.random() - 0.5) * 0.35;
          const spd = 18 + Math.random() * 34;
          this.catchMotes.push({
            x: tip.x + Math.cos(ang) * 4,
            y: tip.y + Math.sin(ang) * 4,
            vx: Math.cos(ang) * spd * 0.85,
            vy: Math.sin(ang) * spd * 0.75 - 16,
            r: 1.0 + Math.random() * 1.8,
            age: 0,
            life: 0.75 + Math.random() * 0.55,
            tone: i % 3 === 0 ? "pink" : i % 3 === 1 ? "ice" : "white",
          });
        }
      }
      for (let i = this.catchMotes.length - 1; i >= 0; i--) {
        const m = this.catchMotes[i];
        m.age += dt;
        m.x += m.vx * dt;
        m.y += m.vy * dt;
        m.vx *= 0.96;
        m.vy -= 10 * dt; // 轻盈反重力上飘
        if (m.age >= m.life) this.catchMotes.splice(i, 1);
      }
    }

    render(t) {
      const ctx = this.ctx;
      ctx.clearRect(0, 0, this.w, this.h);

      // 1. 一镜到底三层景深雪尘与星光散景
      this.drawSnowAndStarDust(ctx, t);

      // 2. 第一幕手写雪花标题装饰（2.20s - 3.95s）
      if (t >= 2.18 && t <= 3.98) {
        this.drawTitleSnowflakes(ctx, t);
      }

      // 3. 纸飞机尾迹微星尘与柔光气流丝带（3.60s - 6.05s）
      if (t >= 3.60 && t <= 6.20) {
        this.drawFlightTrailAndMotes(ctx, t);
      }

      // 4. 核心主角：飞翔并精准落回爱弥斯手中的纸飞机（3.60s - 5.48s）
      if (t >= 3.60 && t <= 5.48) {
        this.drawFlyingPaperPlane(ctx, t);
      }

      // 5. 指尖接机星芒微涟漪（5.36s - 6.35s）
      if (t >= 5.36 && t <= 6.45) {
        this.drawCatchRipple(ctx, t);
      }
    }

    drawSnowAndStarDust(ctx, t) {
      const masterAlpha = t < 1.85 ? 0.14 : smoothstep(1.85, 2.75, t);
      if (masterAlpha <= 0.01) return;

      const starryBlend = smoothstep(4.0, 4.9, t);

      ctx.save();
      for (const p of this.particles) {
        const twinkle = 0.78 + 0.22 * Math.sin(t * 2.1 + p.phase);
        const a = p.alpha * masterAlpha * twinkle;
        if (a <= 0.008) continue;

        if (p.layer === 2) {
          const grad = ctx.createRadialGradient(p.x, p.y, 0, p.x, p.y, p.radius);
          if (p.tone === "ice" && starryBlend > 0.25) {
            grad.addColorStop(0, `rgba(216, 236, 255, ${(a * 0.85).toFixed(3)})`);
            grad.addColorStop(0.55, `rgba(164, 202, 255, ${(a * 0.26).toFixed(3)})`);
            grad.addColorStop(1, "rgba(164, 202, 255, 0)");
          } else if (p.tone === "pink") {
            grad.addColorStop(0, `rgba(255, 214, 231, ${(a * 0.88).toFixed(3)})`);
            grad.addColorStop(0.55, `rgba(255, 133, 179, ${(a * 0.26).toFixed(3)})`);
            grad.addColorStop(1, "rgba(255, 133, 179, 0)");
          } else {
            grad.addColorStop(0, `rgba(255, 248, 250, ${(a * 0.85).toFixed(3)})`);
            grad.addColorStop(0.55, `rgba(220, 234, 255, ${(a * 0.22).toFixed(3)})`);
            grad.addColorStop(1, "rgba(220, 234, 255, 0)");
          }
          ctx.fillStyle = grad;
          ctx.beginPath();
          ctx.arc(p.x, p.y, p.radius, 0, Math.PI * 2);
          ctx.fill();
        } else {
          if (p.tone === "ice" && starryBlend > 0.25) {
            ctx.fillStyle = `rgba(210, 234, 255, ${a.toFixed(3)})`;
          } else if (p.tone === "pink") {
            ctx.fillStyle = `rgba(255, 214, 231, ${a.toFixed(3)})`;
          } else {
            ctx.fillStyle = `rgba(255, 248, 250, ${a.toFixed(3)})`;
          }
          ctx.beginPath();
          ctx.arc(p.x, p.y, p.radius, 0, Math.PI * 2);
          ctx.fill();

          // 星夜阶段：部分中景粒子带极细十字星辉
          if (starryBlend > 0.45 && p.layer === 1 && p.radius > 3.0) {
            const starA = a * starryBlend * 0.48;
            ctx.fillStyle = `rgba(244, 248, 255, ${starA.toFixed(3)})`;
            ctx.beginPath();
            ctx.ellipse(p.x, p.y, p.radius * 2.8, 0.7, 0, 0, Math.PI * 2);
            ctx.ellipse(p.x, p.y, 0.7, p.radius * 2.8, 0, 0, Math.PI * 2);
            ctx.fill();
          }
        }
      }
      ctx.restore();
    }

    drawTitleSnowflakes(ctx, t) {
      const inP = smoothstep(2.22, 2.95, t);
      const outP = 1 - smoothstep(3.60, 3.94, t);
      const alphaBase = inP * outP;
      if (alphaBase <= 0.01) return;

      const cx = this.w * 0.5;
      const cy = this.h * 0.56;
      const span = Math.min(this.w * 0.62, 780);

      ctx.save();
      for (const sf of this.titleSnowflakes) {
        const x = cx + sf.rx * span;
        const y = cy + sf.ry * span + Math.sin(t * 1.4 + sf.phase) * 4;
        const rot = t * sf.rotSpeed + sf.phase;
        const a = alphaBase * (0.68 + 0.32 * Math.sin(t * 2.2 + sf.phase));
        this.drawHexSnowflake(ctx, x, y, sf.size, rot, a, sf.pink);
      }
      ctx.restore();
    }

    drawHexSnowflake(ctx, x, y, r, rot, alpha, isPink) {
      ctx.save();
      ctx.translate(x, y);
      ctx.rotate(rot);
      ctx.strokeStyle = isPink
        ? `rgba(255, 214, 231, ${alpha.toFixed(3)})`
        : `rgba(255, 248, 250, ${alpha.toFixed(3)})`;
      ctx.lineWidth = Math.max(1.0, r * 0.11);
      ctx.lineCap = "round";
      ctx.shadowBlur = 10;
      ctx.shadowColor = "rgba(255, 133, 179, 0.55)";

      for (let i = 0; i < 6; i++) {
        const ang = (i * Math.PI) / 3;
        const dx = Math.cos(ang);
        const dy = Math.sin(ang);
        ctx.beginPath();
        ctx.moveTo(0, 0);
        ctx.lineTo(dx * r, dy * r);
        const bx = dx * r * 0.58;
        const by = dy * r * 0.58;
        const bLen = r * 0.3;
        ctx.moveTo(bx, by);
        ctx.lineTo(bx + Math.cos(ang + 0.55) * bLen, by + Math.sin(ang + 0.55) * bLen);
        ctx.moveTo(bx, by);
        ctx.lineTo(bx + Math.cos(ang - 0.55) * bLen, by + Math.sin(ang - 0.55) * bLen);
        ctx.stroke();
      }
      ctx.restore();
    }

    drawFlightTrailAndMotes(ctx, t) {
      // 1. 细腻星尘尾迹粒子
      ctx.save();
      for (const m of this.trailMotes) {
        const p = clamp01(m.age / m.life);
        const a = (1 - p) * 0.78;
        ctx.fillStyle =
          m.tone === "ice"
            ? `rgba(206, 232, 255, ${a.toFixed(3)})`
            : m.tone === "pink"
            ? `rgba(255, 206, 228, ${a.toFixed(3)})`
            : `rgba(255, 250, 252, ${a.toFixed(3)})`;
        ctx.beginPath();
        ctx.arc(m.x, m.y, m.r * (1 - p * 0.45), 0, Math.PI * 2);
        ctx.fill();
      }
      ctx.restore();

      // 2. 丝绸般细润的纸飞机星光气流尾迹（随落手后 0.45s 内轻柔散尽）
      const tHead = Math.min(t, 5.42);
      const tTail = Math.max(3.60, t - 0.52);
      if (tHead <= tTail + 0.01) return;

      const trailFade =
        smoothstep(3.62, 3.82, t) * (1 - smoothstep(5.32, 5.88, t));
      if (trailFade <= 0.01) return;

      const segs = 28;
      const pts = [];
      for (let i = 0; i <= segs; i++) {
        const st = lerp(tTail, tHead, i / segs);
        const fs = this.computeFlightState(st);
        pts.push({
          x: fs.x - Math.cos(fs.angle) * fs.halfLenPx * 0.52,
          y: fs.y - Math.sin(fs.angle) * fs.halfLenPx * 0.52,
        });
      }

      const p0 = pts[0];
      const p1 = pts[pts.length - 1];
      const cool = smoothstep(3.9, 4.7, t);

      ctx.save();
      ctx.lineCap = "round";
      ctx.lineJoin = "round";

      // 外层极轻星辉光晕带
      const glowGrad = ctx.createLinearGradient(p0.x, p0.y, p1.x, p1.y);
      glowGrad.addColorStop(0, "rgba(210, 230, 255, 0)");
      glowGrad.addColorStop(
        0.55,
        cool > 0.4
          ? `rgba(192, 222, 255, ${(trailFade * 0.22).toFixed(3)})`
          : `rgba(255, 214, 231, ${(trailFade * 0.22).toFixed(3)})`
      );
      glowGrad.addColorStop(1, `rgba(255, 250, 252, ${(trailFade * 0.34).toFixed(3)})`);

      ctx.strokeStyle = glowGrad;
      ctx.lineWidth = 10;
      ctx.beginPath();
      for (let i = 0; i < pts.length; i++) {
        if (i === 0) ctx.moveTo(pts[i].x, pts[i].y);
        else ctx.lineTo(pts[i].x, pts[i].y);
      }
      ctx.stroke();

      // 内层锐利细丝（呼应星空原图里流动的纤细星轨）
      const coreGrad = ctx.createLinearGradient(p0.x, p0.y, p1.x, p1.y);
      coreGrad.addColorStop(0, "rgba(255, 248, 250, 0)");
      coreGrad.addColorStop(0.65, `rgba(224, 238, 255, ${(trailFade * 0.48).toFixed(3)})`);
      coreGrad.addColorStop(1, `rgba(255, 252, 255, ${(trailFade * 0.85).toFixed(3)})`);

      ctx.strokeStyle = coreGrad;
      ctx.lineWidth = 2.0;
      ctx.stroke();
      ctx.restore();
    }

    drawFlyingPaperPlane(ctx, t) {
      const fs = this.computeFlightState(t);

      // 落地交棒渐隐（5.38s - 5.47s，与 starry_plane_patch 同步无缝交给原画纸飞机）
      const handoffOut = 1 - smoothstep(5.38, 5.47, t);
      if (handoffOut <= 0.005) return;

      // 三段无缝外观衔接（零重影、零割裂）：
      // 1) 3.60s - 3.74s：草地原画纸飞机纯净起步（3.64s 起平滑交棒给纤细 3D 折纸）
      // 2) 3.64s - 4.78s：纤细 3D 立体折纸优雅飞翔与右侧压坡度回旋（色彩渐变至星夜银蓝）
      // 3) 4.68s - 5.46s：回旋完面向左侧瞬间，紧致无缝切换为星夜原画高清纸飞机精灵（带原画笔触与涂鸦），一路清晰滑翔稳落指尖！

      const introW = 1 - smoothstep(3.64, 3.76, t);
      const starrySpriteW = smoothstep(4.68, 4.80, t);
      const origamiW = clamp01((1 - introW) * (1 - starrySpriteW));

      // A. 起飞前 160ms：原画草地纸飞机平滑起步
      if (introW > 0.01 && introPlaneLoaded) {
        const w0 = this.w * 0.1414;
        const h0 = this.h * 0.1442;
        const liftP = clamp01((t - 3.60) / 0.16);
        ctx.save();
        ctx.globalAlpha = introW * handoffOut;
        ctx.translate(fs.x, fs.y);
        ctx.rotate(lerp(0, -0.16, liftP));
        ctx.scale(lerp(1.0, 0.78, liftP), 1.0);
        ctx.drawImage(introPlaneImg, -w0 * 0.5, -h0 * 0.5, w0, h0);
        ctx.restore();
      }

      // B. 中段纤细 3D 立体折纸飞翔与回旋（色彩自动匹配星夜银白蓝调）
      if (origamiW > 0.01) {
        drawOrigamiPlane3D(
          ctx,
          fs.x,
          fs.y,
          fs.halfLenPx,
          fs.angle,
          fs.pitch,
          fs.roll,
          fs.coolBlend,
          origamiW * handoffOut
        );
      }

      // C. 末段回旋进近至精准落手：直接使用星夜原画提取的高清纸飞机精灵（大小/色彩/涂鸦 100% 统一！）
      if (starrySpriteW > 0.01 && starryPlaneLoaded) {
        const approachP = clamp01((t - 4.68) / (5.42 - 4.68));
        const scaleMult = lerp(0.76, 1.00, easeOutCubic(approachP));
        const drawW = fs.targetW * scaleMult;
        const drawH = fs.targetH * scaleMult;

        // 沿滑翔切线自然微倾，在 5.42s 落地时精确归零（0.0° 误差对齐原画纸飞机！）
        let deltaAng = fs.angle - STARRY_PLANE.naturalAngleRad;
        while (deltaAng > Math.PI) deltaAng -= Math.PI * 2;
        while (deltaAng < -Math.PI) deltaAng += Math.PI * 2;
        const rot = deltaAng * (1 - smoothstep(5.12, 5.40, t)) * 0.72;

        ctx.save();
        ctx.globalAlpha = starrySpriteW * handoffOut;
        ctx.translate(fs.x, fs.y);
        ctx.rotate(rot);
        ctx.shadowBlur = lerp(14, 0, smoothstep(5.16, 5.42, t));
        ctx.shadowColor = "rgba(196, 224, 255, 0.55)";
        ctx.drawImage(starryPlaneImg, -drawW * 0.5, -drawH * 0.5, drawW, drawH);
        ctx.restore();
      }
    }

    drawCatchRipple(ctx, t) {
      const tip = starryNormToScreen(STARRY_PLANE.fingertipX, STARRY_PLANE.fingertipY, this.w, this.h);

      // 1. 细腻清亮的指尖星芒扩散细环（5.38s - 6.18s）
      const p = clamp01((t - 5.38) / 0.78);
      if (p > 0 && p < 1) {
        const ease = easeOutQuart(p);
        const r1 = lerp(8, 68, ease);
        const a1 = (1 - ease) * 0.78;

        ctx.save();
        ctx.strokeStyle = `rgba(232, 244, 255, ${a1.toFixed(3)})`;
        ctx.lineWidth = lerp(2.4, 0.8, ease);
        ctx.shadowBlur = 16;
        ctx.shadowColor = "rgba(180, 218, 255, 0.82)";
        ctx.beginPath();
        ctx.arc(tip.x, tip.y, r1, 0, Math.PI * 2);
        ctx.stroke();

        // 指尖一闪而过的细腻柔光星芒（呼应原画星光质感）
        const starEnv = Math.sin(clamp01((t - 5.36) / 0.56) * Math.PI);
        if (starEnv > 0.01) {
          const halo = ctx.createRadialGradient(tip.x, tip.y, 0, tip.x, tip.y, 34);
          halo.addColorStop(0, `rgba(255, 252, 255, ${(starEnv * 0.65).toFixed(3)})`);
          halo.addColorStop(0.45, `rgba(198, 226, 255, ${(starEnv * 0.30).toFixed(3)})`);
          halo.addColorStop(1, "rgba(198, 226, 255, 0)");
          ctx.fillStyle = halo;
          ctx.beginPath();
          ctx.arc(tip.x, tip.y, 34, 0, Math.PI * 2);
          ctx.fill();

          const sLen = lerp(8, 36, starEnv);
          ctx.fillStyle = `rgba(255, 252, 255, ${(starEnv * 0.94).toFixed(3)})`;
          ctx.beginPath();
          ctx.ellipse(tip.x, tip.y, sLen, 1.6, -0.22, 0, Math.PI * 2);
          ctx.ellipse(tip.x, tip.y, 1.6, sLen * 0.88, -0.22, 0, Math.PI * 2);
          ctx.fill();
        }
        ctx.restore();
      }

      // 2. 接机瞬间的微星尘上飘
      ctx.save();
      for (const m of this.catchMotes) {
        const mp = clamp01(m.age / m.life);
        const a = (1 - mp) * 0.85;
        ctx.fillStyle =
          m.tone === "pink"
            ? `rgba(255, 210, 232, ${a.toFixed(3)})`
            : m.tone === "ice"
            ? `rgba(208, 234, 255, ${a.toFixed(3)})`
            : `rgba(255, 252, 255, ${a.toFixed(3)})`;
        ctx.beginPath();
        ctx.arc(m.x, m.y, m.r * (1 - mp * 0.45), 0, Math.PI * 2);
        ctx.fill();
      }
      ctx.restore();
    }
  }

  // =========================================================================
  // 主时间轴编排器（V6 · 精简双幕 · 纸飞机归手）
  // =========================================================================
  const fxSystem = new CinematicFxSystem(fxCanvas, fxCtx);
  const audio = new AdaptiveAudioEngine(config.audio);

  let antigravityReady = isPreview;
  let started = false;
  let exiting = false;
  let startTime = 0;
  let lastFrameTime = 0;
  let fadeOutStartTime = null;

  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.addEventListener("message", (event) => {
      const msg = event.data;
      if (msg === "ANTIGRAVITY_READY") {
        antigravityReady = true;
      } else if (msg === "FORCE_SKIP") {
        audio.fadeOut(0.15);
        exiting = true;
      }
    });
  }

  function triggerSkip() {
    if (exiting) return;
    exiting = true;
    audio.fadeOut(0.15);
    postToHost("SKIP");
  }

  window.addEventListener("keydown", (e) => {
    if (e.key === "Escape") {
      e.preventDefault();
      triggerSkip();
    }
  });
  window.addEventListener("pointerdown", (e) => {
    if (e.button === 0) triggerSkip();
  });
  window.addEventListener("resize", () => {
    fxSystem.resize();
  });

  function updateTimeline(t) {
    const w = window.innerWidth;
    const h = window.innerHeight;

    // =======================================================================
    // 第二幕（底层，3.75s 起随第一幕草地羽化退去而自然显露）：原色 4K 星空爱弥斯
    // =======================================================================
    if (t >= 3.70) {
      act2Layer.style.display = "block";
      act2Layer.style.opacity = "1";

      // 极轻盈沉稳的失重缓拉远（1.06 -> 1.015），拒绝花哨晃动，让原图星海与人物美感完整舒展
      const p2 = clamp01((t - 3.85) / 3.45);
      const ease2 = easeOutCubic(p2);
      const s2 = lerp(1.06, 1.012, ease2);
      const tx2 = lerp(-w * 0.012, 0, ease2);
      const ty2 = lerp(h * 0.014, 0, ease2);
      const c2 = clampCamera(tx2, ty2, s2, w, h);

      act2CamState.scale = s2;
      act2CamState.tx = c2.tx;
      act2CamState.ty = c2.ty;
      act2Camera.style.transform = `translate3d(${c2.tx.toFixed(2)}px, ${c2.ty.toFixed(2)}px, 0) scale(${s2.toFixed(4)})`;

      // 3.85s - 4.65s 从轻度柔焦自然合焦到 4K 锐利星空
      const focusP = easeOutCubic(clamp01((t - 3.85) / 0.80));
      const blur2 = lerp(5.5, 0, focusP);
      act2Camera.style.filter = blur2 > 0.05 ? `blur(${blur2.toFixed(2)}px)` : "none";

      // 空手修补层：在 5.38s 纸飞机落手前保持 1（手是空的），5.38s-5.47s 无缝融隐让原画纸飞机出现！
      const patchOpacity = t <= 5.38 ? 1 : 1 - smoothstep(5.38, 5.47, t);
      imgStarryPatch.style.opacity = patchOpacity.toFixed(3);
    } else {
      act2Layer.style.display = "none";
    }

    // =======================================================================
    // 第一幕（0.00s - 4.78s）：草地拉远 + 暖阳转冷 + 手写雪花字 + 纸飞机气流羽化退场
    // =======================================================================
    if (t < 4.82) {
      act1Layer.style.display = "block";

      // 0.00s - 2.45s 原样保留的电影拉远
      let scale1 = 1.00;
      if (t < 0.35) {
        scale1 = lerp(2.15, 2.13, clamp01(t / 0.35));
      } else if (t < 2.45) {
        const pullP = clamp01((t - 0.35) / 2.10);
        scale1 = lerp(2.13, 1.00, cubicBezier(0.38, 0.05, 0.24, 1.0, pullP));
      } else if (t >= 3.60) {
        // 纸飞机起飞后，草地轻微慢退，为星空让出层次
        const driftP = clamp01((t - 3.60) / 1.15);
        scale1 = lerp(1.00, 1.045, easeInOutSine(driftP));
      }
      introCropBox.style.transform = `scale(${scale1.toFixed(4)})`;

      // 3.60s 起飞瞬间无缝擦除草地原图静态纸飞机
      imgIntroPatch.style.opacity = t >= 3.60 ? "1" : "0";

      // 2.05s - 2.95s 暖阳转冷虚焦
      const coolP = clamp01((t - 2.05) / 0.90);
      const coolEase = easeOutCubic(coolP);
      const exitExtraBlur = smoothstep(3.80, 4.68, t) * 4.0;
      const bgBlur = lerp(0, 4.5, coolEase) + exitExtraBlur;
      const bgBright = lerp(1.0, 0.58, coolEase);
      const bgSat = lerp(1.0, 0.68, coolEase);
      introCropBox.style.filter =
        coolP > 0 || exitExtraBlur > 0
          ? `blur(${bgBlur.toFixed(2)}px) brightness(${bgBright.toFixed(3)}) saturate(${bgSat.toFixed(3)})`
          : "none";
      act1CoolVeil.style.opacity = (0.44 * coolEase).toFixed(3);

      // 2.20s - 3.96s 手写雪花招牌字 + 副标题
      if (t >= 2.20 && t <= 3.98) {
        const titleInP = clamp01((t - 2.20) / 0.80);
        const titleFadeP = clamp01((t - 3.58) / 0.36);
        const easeIn = easeOutCubic(titleInP);

        const tOpacity = titleFadeP > 0 ? 1 - easeInOutSine(titleFadeP) : easeIn;
        const tBlur = titleFadeP > 0 ? lerp(0, 7, titleFadeP) : lerp(10, 0, easeIn);
        let tScale = lerp(0.91, 1.01, easeIn);
        if (t > 3.00 && t <= 3.58) {
          tScale = lerp(1.01, 1.02, clamp01((t - 3.00) / 0.58));
        } else if (t > 3.58) {
          tScale = lerp(1.02, 1.05, titleFadeP);
        }

        const glowAlpha = (Math.sin(titleInP * Math.PI) * 0.28 + 0.42) * (1 - titleFadeP * 0.5);
        activeTitleEl.style.opacity = tOpacity.toFixed(3);
        activeTitleEl.style.transform = `scale(${tScale.toFixed(4)})`;
        if (usingTitleImage) {
          activeTitleEl.style.filter =
            `blur(${tBlur.toFixed(2)}px) ` +
            `drop-shadow(0 0 22px rgba(255, 214, 231, ${glowAlpha.toFixed(2)})) ` +
            `drop-shadow(0 6px 26px rgba(9, 7, 12, 0.58))`;
        } else {
          activeTitleEl.style.filter = `blur(${tBlur.toFixed(2)}px)`;
        }

        const subInP = clamp01((t - 2.34) / 0.68);
        const subOpacity = titleFadeP > 0 ? 1 - easeInOutSine(titleFadeP) : easeOutCubic(subInP);
        act1Subtitle.style.opacity = subOpacity.toFixed(3);
        act1Subtitle.style.transform = `translateY(${lerp(8, 0, easeOutCubic(subInP)).toFixed(2)}px)`;
      } else if (t > 3.98) {
        activeTitleEl.style.opacity = "0";
        act1Subtitle.style.opacity = "0";
      }

      // 3.76s - 4.76s：随纸飞机自左上向右掠过的气流，用大羽化斜向渐变蒙版如薄雪般拂开草地，丝滑露出原色星空（零白闪、零硬切！）
      if (t >= 3.76) {
        const sweepP = easeInOutSine(clamp01((t - 3.76) / 0.98));
        // 透明区（露出星空）从左上/上方顺着纸飞机飞行方向向右下柔和推进
        const clearStop = lerp(-42, 118, sweepP);
        const solidStop = clearStop + 44; // 44% 超宽柔边羽化，毫无生硬切线！
        const maskVal = `linear-gradient(112deg, rgba(0,0,0,0) ${clearStop.toFixed(1)}%, rgba(0,0,0,1) ${solidStop.toFixed(1)}%)`;
        act1Layer.style.webkitMaskImage = maskVal;
        act1Layer.style.maskImage = maskVal;
        act1Layer.style.opacity = (1 - smoothstep(4.52, 4.78, t)).toFixed(3);
      } else {
        act1Layer.style.webkitMaskImage = "none";
        act1Layer.style.maskImage = "none";
        act1Layer.style.opacity = "1";
      }

      if (t >= 3.62) audio.triggerCue("planeGlide");
    } else {
      act1Layer.style.display = "none";
    }

    if (t >= 5.38) audio.triggerCue("planeCatch");

    // =======================================================================
    // 启程祝福落字（5.72s 落定于星空右下留白区，错拍柔和浮现）
    // =======================================================================
    if (t >= 5.72) {
      audio.triggerCue("blessingChord");
      const mainP = easeOutCubic(clamp01((t - 5.72) / 0.72));
      blessingMain.style.opacity = mainP.toFixed(3);
      const mainBlur = lerp(7.0, 0, mainP);
      blessingMain.style.filter = mainBlur > 0.05 ? `blur(${mainBlur.toFixed(2)}px)` : "none";
      const ls = lerp(0.025, 0.075, mainP);
      blessingMain.style.letterSpacing = `${ls.toFixed(3)}em`;

      const subP = easeOutCubic(clamp01((t - 5.94) / 0.56));
      blessingSub.style.opacity = subP.toFixed(3);
      blessingSub.style.transform = `translateY(${lerp(7, 0, subP).toFixed(2)}px)`;

      if (t > 6.44) {
        const breath = 1 + Math.sin((t - 6.44) * 1.4) * 0.008;
        blessingMain.style.transform = `scale(${breath.toFixed(4)})`;
      }
    }

    // =======================================================================
    // 晨雾散开进软件（7.30s 触发 500ms 宿主淡出 + 鼠标穿透；若软件未就绪则星尘待机）
    // =======================================================================
    const readyToLeave = antigravityReady || t >= config.maxWaitSeconds;
    if (t >= 7.30 && readyToLeave && !exiting) {
      exiting = true;
      fadeOutStartTime = t;
      audio.fadeOut(0.52);
      postToHost("FADE_OUT:500");
    }

    if (fadeOutStartTime !== null) {
      const mistP = clamp01((t - fadeOutStartTime) / 0.48);
      const mistEase = easeOutCubic(mistP);
      stageRoot.style.filter = `blur(${lerp(0, 7.5, mistEase).toFixed(2)}px)`;
      stageRoot.style.transform = `scale(${lerp(1, 1.02, mistEase).toFixed(4)})`;
    }
  }

  function frameLoop(now) {
    if (!started) return;
    const t = (now - startTime) / 1000;
    const dt = Math.min((now - lastFrameTime) / 1000, 0.05);
    lastFrameTime = now;

    updateTimeline(t);
    fxSystem.update(dt, t);
    fxSystem.render(t);

    requestAnimationFrame(frameLoop);
  }

  async function boot() {
    applyStaticLayoutConfig();
    buildPaperTexture();
    fxSystem.resize();

    await Promise.all([
      preloadAssetImage("https://aemeath-assets.local/intro_grass.png", imgIntro, fallbackIntro),
      preloadAssetImage("https://aemeath-assets.local/intro_plane_patch.png", imgIntroPatch, null),
      preloadAssetImage("https://aemeath-assets.local/starry_night.jpg", imgStarry, fallbackStarry),
      preloadAssetImage("https://aemeath-assets.local/starry_plane_patch.png", imgStarryPatch, null),
      preloadCanvasSprite(introPlaneImg, "https://aemeath-assets.local/paper_plane.png", (ok) => {
        introPlaneLoaded = ok;
      }),
      preloadCanvasSprite(starryPlaneImg, "https://aemeath-assets.local/starry_plane_sprite.png", (ok) => {
        starryPlaneLoaded = ok;
      }),
      preloadAssetImage(
        "https://aemeath-assets.local/title_calligraphy.png",
        imgTitle,
        titleFallback,
        (fallbackEl) => {
          usingTitleImage = false;
          activeTitleEl = fallbackEl;
          fallbackEl.removeAttribute("hidden");
        }
      ),
      audio.prepare(),
    ]);

    fxSystem.render(0);
    updateTimeline(0);

    started = true;
    startTime = performance.now();
    lastFrameTime = startTime;

    postToHost("READY");
    requestAnimationFrame(frameLoop);
    audio.start();
  }

  boot();
})();
