#!/usr/bin/env node
/**
 * Headless deterministic preview recorder for 《鸣潮》爱弥斯「赠与雪中的你」Launcher.
 * Uses Chrome/Edge CDP over --remote-debugging-pipe (no TCP sockets, no external npm deps).
 * Captures deterministic virtual-clock frames and invokes encode_video.py to produce MP4 (and optional GIF).
 */

import { spawn, spawnSync } from "node:child_process";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const PROJECT_ROOT = path.resolve(__dirname, "..");

const MIME_TYPES = {
  ".html": "text/html; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".js": "application/javascript; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".png": "image/png",
  ".jpg": "image/jpeg",
  ".jpeg": "image/jpeg",
  ".webp": "image/webp",
  ".svg": "image/svg+xml",
  ".mp3": "audio/mpeg",
  ".wav": "audio/wav",
};

function parseArgs(argv) {
  const opts = {
    width: 1280,
    height: 720,
    fps: 60,
    duration: 8.0,
    out: path.join(__dirname, "output", "preview_latest.mp4"),
    gif: "",
    keepFrames: false,
    fadeOut: true,
    browser: "",
    keyframesDir: "",
  };
  for (let i = 2; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === "--width") opts.width = Number(argv[++i]);
    else if (arg === "--height") opts.height = Number(argv[++i]);
    else if (arg === "--fps") opts.fps = Number(argv[++i]);
    else if (arg === "--duration") opts.duration = Number(argv[++i]);
    else if (arg === "--out") opts.out = path.resolve(argv[++i]);
    else if (arg === "--gif") opts.gif = path.resolve(argv[++i]);
    else if (arg === "--keep-frames") opts.keepFrames = true;
    else if (arg === "--no-fadeout") opts.fadeOut = false;
    else if (arg === "--browser") opts.browser = argv[++i];
    else if (arg === "--keyframes-dir") opts.keyframesDir = path.resolve(argv[++i]);
    else if (arg === "--help" || arg === "-h") {
      console.log(`Usage: node record_preview.mjs [options]
  --width <px>          Viewport width (default: 1280)
  --height <px>         Viewport height (default: 720)
  --fps <n>             Target frame rate (default: 60)
  --duration <sec>      Duration in seconds (default: 8.0)
  --out <path>          Output MP4 path (default: preview/output/preview_latest.mp4)
  --gif <path>          Optional output GIF path
  --keyframes-dir <dir> Optional directory to save 16 representative keyframe PNGs
  --no-fadeout          Disable simulated host fadeout when FADE_OUT is posted
  --keep-frames         Keep temporary PNG frame directory
  --browser <path>      Explicit path to chrome.exe or msedge.exe`);
      process.exit(0);
    }
  }
  return opts;
}

function findBrowser(explicit) {
  if (explicit && fs.existsSync(explicit)) return explicit;
  const candidates = [
    "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
    "C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe",
    "C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe",
    "C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe",
  ];
  for (const c of candidates) {
    if (fs.existsSync(c)) return c;
  }
  throw new Error("No Chrome or Edge executable found.");
}

function loadConfig() {
  const cfgPath = path.join(PROJECT_ROOT, "config.json");
  if (!fs.existsSync(cfgPath)) return {};
  return JSON.parse(fs.readFileSync(cfgPath, "utf8"));
}

function createCdpClient(proc) {
  let buf = Buffer.alloc(0);
  let nextId = 1;
  const pending = new Map();
  const listeners = new Map();

  proc.stdio[4].on("data", (chunk) => {
    buf = Buffer.concat([buf, chunk]);
    while (true) {
      const idx = buf.indexOf(0);
      if (idx === -1) break;
      const msgStr = buf.subarray(0, idx).toString("utf8");
      buf = buf.subarray(idx + 1);
      if (!msgStr) continue;
      const msg = JSON.parse(msgStr);
      if (msg.id && pending.has(msg.id)) {
        const { resolve, reject } = pending.get(msg.id);
        pending.delete(msg.id);
        if (msg.error) reject(new Error(`${msg.error.code}: ${msg.error.message}`));
        else resolve(msg.result);
      } else if (msg.method) {
        const cbs = listeners.get(msg.method) || [];
        for (const cb of cbs) cb(msg.params, msg.sessionId);
      }
    }
  });

  function send(method, params = {}, sessionId = undefined) {
    return new Promise((resolve, reject) => {
      const id = nextId++;
      pending.set(id, { resolve, reject });
      const payload = { id, method, params };
      if (sessionId) payload.sessionId = sessionId;
      proc.stdio[3].write(JSON.stringify(payload) + "\0");
    });
  }

  function on(method, cb) {
    if (!listeners.has(method)) listeners.set(method, []);
    listeners.get(method).push(cb);
  }

  return { send, on };
}

function buildInitScript(configObj, fadeOutEnabled) {
  const cfgJson = JSON.stringify(configObj);
  return `(() => {
    window.__LAUNCHER_CONFIG__ = ${cfgJson};
    window.__PREVIEW_MODE__ = true;
    window.__PREVIEW_READY__ = false;
    window.__PREVIEW_FADE_START__ = null;
    window.__PREVIEW_FADE_MS__ = 450;

    let virtualNow = 0;
    let rafNextId = 1;
    let rafQueue = new Map();

    const origPerfNow = performance.now.bind(performance);
    performance.now = () => virtualNow;
    Date.now = () => 1700000000000 + virtualNow;

    window.requestAnimationFrame = (cb) => {
      const id = rafNextId++;
      rafQueue.set(id, cb);
      return id;
    };
    window.cancelAnimationFrame = (id) => {
      rafQueue.delete(id);
    };

    window.__advanceFrame = (dtMs) => {
      virtualNow += dtMs;
      const batch = Array.from(rafQueue.entries());
      rafQueue.clear();
      for (const [, cb] of batch) {
        cb(virtualNow);
      }
      if (${fadeOutEnabled ? "true" : "false"} && window.__PREVIEW_FADE_START__ !== null) {
        const elapsed = virtualNow - window.__PREVIEW_FADE_START__;
        const p = Math.max(0, Math.min(1, elapsed / window.__PREVIEW_FADE_MS__));
        const eased = 0.5 - 0.5 * Math.cos(Math.PI * p);
        const root = document.getElementById("stage-root");
        if (root) root.style.opacity = (1 - eased).toFixed(4);
      }
    };

    window.chrome = window.chrome || {};
    window.chrome.webview = {
      addEventListener: () => {},
      postMessage: (msg) => {
        if (msg === "READY") {
          window.__PREVIEW_READY__ = true;
        } else if (typeof msg === "string" && msg.startsWith("FADE_OUT")) {
          const parts = msg.split(":");
          const dur = parts[1] ? Number(parts[1]) : 450;
          window.__PREVIEW_FADE_MS__ = Math.max(120, Math.min(1500, dur || 450));
          window.__PREVIEW_FADE_START__ = virtualNow;
        }
      },
    };
  })();`;
}

function resolveVirtualUrl(urlStr) {
  let u;
  try {
    u = new URL(urlStr);
  } catch {
    return null;
  }
  let baseDir = null;
  if (u.hostname === "aemeath.local") baseDir = path.join(PROJECT_ROOT, "web");
  else if (u.hostname === "aemeath-assets.local") baseDir = path.join(PROJECT_ROOT, "assets");
  else return null;

  let rel = decodeURIComponent(u.pathname).replace(/^\/+/, "");
  if (!rel) rel = "index.html";
  const resolved = path.resolve(baseDir, rel);
  if (!resolved.startsWith(baseDir + path.sep) && resolved !== baseDir) {
    return { status: 403, body: Buffer.from("Forbidden"), contentType: "text/plain" };
  }
  if (!fs.existsSync(resolved) || fs.statSync(resolved).isDirectory()) {
    return { status: 404, body: Buffer.from("Not Found"), contentType: "text/plain" };
  }
  const ext = path.extname(resolved).toLowerCase();
  return {
    status: 200,
    body: fs.readFileSync(resolved),
    contentType: MIME_TYPES[ext] || "application/octet-stream",
  };
}

async function main() {
  const opts = parseArgs(process.argv);
  const browserPath = findBrowser(opts.browser);
  const config = loadConfig();

  const totalFrames = Math.max(1, Math.round(opts.duration * opts.fps));
  const stepMs = 1000 / opts.fps;

  const tempRoot = fs.mkdtempSync(path.join(os.tmpdir(), "aemeath-preview-"));
  const userDataDir = path.join(tempRoot, "chrome-profile");
  const framesDir = path.join(tempRoot, "frames");
  fs.mkdirSync(userDataDir, { recursive: true });
  fs.mkdirSync(framesDir, { recursive: true });

  const proc = spawn(
    browserPath,
    [
      "--headless=new",
      "--no-sandbox",
      "--remote-debugging-pipe",
      "--autoplay-policy=no-user-gesture-required",
      "--disable-background-timer-throttling",
      "--hide-scrollbars",
      `--window-size=${opts.width},${opts.height}`,
      `--user-data-dir=${userDataDir}`,
      "about:blank",
    ],
    { stdio: ["ignore", "pipe", "pipe", "pipe", "pipe"] }
  );

  const cdp = createCdpClient(proc);
  const stderrChunks = [];
  proc.stderr.on("data", (d) => stderrChunks.push(d));

  try {
    const { targetInfos } = await cdp.send("Target.getTargets");
    const pageTarget = targetInfos.find((t) => t.type === "page");
    if (!pageTarget) throw new Error("No page target found");

    const { sessionId } = await cdp.send("Target.attachToTarget", {
      targetId: pageTarget.targetId,
      flatten: true,
    });

    await cdp.send("Page.enable", {}, sessionId);
    await cdp.send("Runtime.enable", {}, sessionId);
    await cdp.send(
      "Emulation.setDeviceMetricsOverride",
      {
        width: opts.width,
        height: opts.height,
        deviceScaleFactor: 1,
        mobile: false,
      },
      sessionId
    );

    await cdp.send(
      "Page.addScriptToEvaluateOnNewDocument",
      { source: buildInitScript(config, opts.fadeOut) },
      sessionId
    );

    await cdp.send(
      "Fetch.enable",
      {
        patterns: [
          { urlPattern: "https://aemeath.local/*" },
          { urlPattern: "https://aemeath-assets.local/*" },
        ],
      },
      sessionId
    );

    cdp.on("Fetch.requestPaused", async (params, sid) => {
      const resp = resolveVirtualUrl(params.request.url);
      if (!resp) {
        await cdp.send("Fetch.failRequest", { requestId: params.requestId, errorReason: "Failed" }, sid).catch(() => {});
        return;
      }
      await cdp
        .send(
          "Fetch.fulfillRequest",
          {
            requestId: params.requestId,
            responseCode: resp.status,
            responseHeaders: [
              { name: "Content-Type", value: resp.contentType },
              { name: "Access-Control-Allow-Origin", value: "*" },
            ],
            body: resp.body.toString("base64"),
          },
          sid
        )
        .catch(() => {});
    });

    let pageExceptionCount = 0;
    cdp.on("Runtime.exceptionThrown", (params) => {
      pageExceptionCount++;
      console.error("PAGE_EXCEPTION:", JSON.stringify(params.exceptionDetails));
    });

    const tStart = Date.now();
    console.log("STEP: navigating...");
    await cdp.send("Page.navigate", { url: "https://aemeath.local/index.html" }, sessionId);

    // Wait until web/app.js signals READY
    console.log("STEP: waiting for READY...");
    for (let i = 0; i < 100; i++) {
      const res = await cdp.send(
        "Runtime.evaluate",
        { expression: "Boolean(window.__PREVIEW_READY__)", returnByValue: true },
        sessionId
      );
      if (res.result && res.result.value === true) break;
      await new Promise((r) => setTimeout(r, 50));
      if (i === 99) throw new Error("Timed out waiting for window.__PREVIEW_READY__");
    }

    const assetCheckRes = await cdp.send(
      "Runtime.evaluate",
      {
        expression: `JSON.stringify({
          images: ["img-intro", "img-intro-patch", "img-title", "img-starry", "img-starry-patch"].map(id => {
            const el = document.getElementById(id);
            return {
              id,
              loaded: Boolean(el && el.complete && el.naturalWidth > 0 && !el.hidden && !el.classList.contains("hidden")),
              naturalWidth: el ? el.naturalWidth : 0,
              naturalHeight: el ? el.naturalHeight : 0
            };
          }),
          titleFallbackHidden: (() => {
            const el = document.getElementById("title-fallback");
            return Boolean(!el || el.hidden || el.classList.contains("hidden") || getComputedStyle(el).display === "none");
          })(),
          fallbacksVisible: ["fallback-intro", "fallback-starry", "title-fallback"]
            .filter(id => {
              const el = document.getElementById(id);
              return el && !el.hidden && !el.classList.contains("hidden") && getComputedStyle(el).display !== "none";
            })
        })`,
        returnByValue: true,
      },
      sessionId
    );
    const assetData = JSON.parse(assetCheckRes.result.value);
    assetData.pageExceptions = pageExceptionCount;
    console.log("ASSETS_CHECK:", JSON.stringify(assetData));

    console.log(`STEP: READY received, capturing ${totalFrames} frames...`);
    // Capture frames deterministically
    for (let f = 0; f < totalFrames; f++) {
      if (f > 0) {
        await cdp.send(
          "Runtime.evaluate",
          { expression: `window.__advanceFrame(${stepMs})`, returnByValue: true },
          sessionId
        );
      }
      const { data } = await cdp.send("Page.captureScreenshot", { format: "png" }, sessionId);
      const frameFile = path.join(framesDir, `frame_${String(f).padStart(4, "0")}.png`);
      fs.writeFileSync(frameFile, Buffer.from(data, "base64"));
      if ((f + 1) % 30 === 0 || f + 1 === totalFrames) {
        console.log(`PROGRESS: ${f + 1}/${totalFrames}`);
      }
    }

    const captureMs = Date.now() - tStart;
    console.log(`CAPTURE_OK frames=${totalFrames} resolution=${opts.width}x${opts.height} fps=${opts.fps} duration=${opts.duration}s elapsed_ms=${captureMs}`);

    if (opts.keyframesDir) {
      fs.mkdirSync(opts.keyframesDir, { recursive: true });
      for (const f of fs.readdirSync(opts.keyframesDir)) {
        if (/^keyframe_.*\.png$/i.test(f)) {
          fs.unlinkSync(path.join(opts.keyframesDir, f));
        }
      }
      const sampleTimes = [0.20, 2.85, 3.62, 3.90, 4.20, 4.46, 4.70, 4.92, 5.14, 5.30, 5.42, 5.56, 6.05, 6.75, 7.25, 7.60];
      for (const sec of sampleTimes) {
        const idx = Math.min(totalFrames - 1, Math.max(0, Math.round(sec * opts.fps)));
        const src = path.join(framesDir, `frame_${String(idx).padStart(4, "0")}.png`);
        const dst = path.join(opts.keyframesDir, `keyframe_${sec.toFixed(2)}s.png`);
        if (fs.existsSync(src)) fs.copyFileSync(src, dst);
      }
      console.log(`KEYFRAMES_OK dir=${opts.keyframesDir}`);
    }

    // Encode MP4 (and optional GIF) with Python OpenCV/Pillow
    const pyArgs = [
      path.join(__dirname, "encode_video.py"),
      "--frames-dir",
      framesDir,
      "--out-mp4",
      opts.out,
      "--fps",
      String(opts.fps),
    ];
    if (opts.gif) {
      pyArgs.push("--out-gif", opts.gif);
    }

    const pyRes = spawnSync("python", pyArgs, { encoding: "utf8" });
    if (pyRes.stdout) process.stdout.write(pyRes.stdout);
    if (pyRes.stderr) process.stderr.write(pyRes.stderr);
    if (pyRes.status !== 0) {
      throw new Error(`encode_video.py exited with code ${pyRes.status}`);
    }
  } finally {
    proc.kill();
    await new Promise((r) => setTimeout(r, 250));
    if (!opts.keepFrames) {
      try {
        fs.rmSync(tempRoot, { recursive: true, force: true });
      } catch {
        // Ignore transient Windows file lock
      }
    } else {
      console.log(`FRAMES_KEPT dir=${framesDir}`);
    }
  }
}

main().catch((err) => {
  console.error("RECORD_ERROR:", err);
  process.exit(1);
});
