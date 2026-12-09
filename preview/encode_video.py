"""Encode a sequence of PNG frames into MP4 (and optional GIF) using OpenCV and Pillow."""

import argparse
import glob
import os
import sys

import cv2
from PIL import Image


def encode_mp4(frame_paths: list[str], out_path: str, fps: float) -> tuple[int, int, int]:
    if not frame_paths:
        raise RuntimeError("No frames found to encode.")

    first = cv2.imread(frame_paths[0])
    if first is None:
        raise RuntimeError(f"Failed to read first frame: {frame_paths[0]}")
    height, width = first.shape[:2]

    fourcc = cv2.VideoWriter_fourcc(*"mp4v")
    writer = cv2.VideoWriter(out_path, fourcc, fps, (width, height))
    if not writer.isOpened():
        raise RuntimeError(f"cv2.VideoWriter failed to open: {out_path}")

    written = 0
    try:
        for p in frame_paths:
            img = cv2.imread(p)
            if img is None:
                continue
            if img.shape[1] != width or img.shape[0] != height:
                img = cv2.resize(img, (width, height), interpolation=cv2.INTER_AREA)
            writer.write(img)
            written += 1
    finally:
        writer.release()

    return width, height, written


def encode_gif(frame_paths: list[str], out_path: str, fps: float, stride: int = 2, max_width: int = 720) -> None:
    sampled = frame_paths[::max(1, stride)]
    effective_fps = fps / max(1, stride)
    duration_ms = max(20, int(round(1000.0 / effective_fps)))

    pil_frames = []
    for p in sampled:
        im = Image.open(p).convert("RGB")
        if im.width > max_width:
            ratio = max_width / im.width
            im = im.resize((max_width, int(round(im.height * ratio))), Image.Resampling.LANCZOS)
        pil_frames.append(im.quantize(colors=128, method=Image.Quantize.FASTOCTREE))

    if not pil_frames:
        return

    pil_frames[0].save(
        out_path,
        save_all=True,
        append_images=pil_frames[1:],
        duration=duration_ms,
        loop=0,
        optimize=True,
    )


def main() -> int:
    parser = argparse.ArgumentParser(description="Encode PNG frame sequence to MP4/GIF.")
    parser.add_argument("--frames-dir", required=True, help="Directory containing frame_*.png")
    parser.add_argument("--out-mp4", required=True, help="Output MP4 path")
    parser.add_argument("--out-gif", default="", help="Optional output GIF path")
    parser.add_argument("--fps", type=float, default=60.0, help="Frame rate")
    args = parser.parse_args()

    pattern = os.path.join(args.frames_dir, "frame_*.png")
    frame_paths = sorted(glob.glob(pattern))
    if not frame_paths:
        print(f"No frames matched {pattern}", file=sys.stderr)
        return 1

    os.makedirs(os.path.dirname(os.path.abspath(args.out_mp4)), exist_ok=True)
    width, height, written = encode_mp4(frame_paths, args.out_mp4, args.fps)
    mp4_size = os.path.getsize(args.out_mp4)
    print(f"MP4_OK path={args.out_mp4} width={width} height={height} fps={args.fps} frames={written} bytes={mp4_size}")

    if args.out_gif:
        os.makedirs(os.path.dirname(os.path.abspath(args.out_gif)), exist_ok=True)
        stride = 2 if args.fps >= 45 else 1
        encode_gif(frame_paths, args.out_gif, args.fps, stride=stride)
        gif_size = os.path.getsize(args.out_gif)
        print(f"GIF_OK path={args.out_gif} bytes={gif_size}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
