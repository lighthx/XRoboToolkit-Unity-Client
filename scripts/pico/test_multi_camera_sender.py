#!/usr/bin/env python3
"""
Multi-port H.264 TCP test stream sender for XRoboToolkit-Unity-Client.

Streams distinct synthetic H.264 Annex-B test patterns simultaneously to
multiple TCP ports (default: 12345, 12346, 12347) using the exact framing
expected by com.picovr.robotassistantlib.MediaDecoder:
    [4-byte big-endian payload length][H.264 access unit bytes]

Example (over USB with adb forward):
    adb forward tcp:12345 tcp:12345
    adb forward tcp:12346 tcp:12346
    adb forward tcp:12347 tcp:12347
    python3 scripts/pico/test_multi_camera_sender.py --host 127.0.0.1 --ports 12345,12346,12347 --duration 15
"""

import argparse
import os
import socket
import struct
import subprocess
import sys
import threading
import time
from typing import List


def split_annex_b_access_units(stream):
    """Yield Annex-B H.264 access units (SPS/PPS combined with the following IDR/slice)."""
    buf = bytearray()
    pending_headers = bytearray()
    start_code = b"\x00\x00\x00\x01"
    fd = stream.fileno()

    def find_start(data: bytearray, offset: int) -> int:
        return data.find(start_code, offset)

    while True:
        chunk = os.read(fd, 65536)
        if not chunk:
            break
        buf.extend(chunk)

        while True:
            first = find_start(buf, 0)
            if first < 0:
                buf.clear()
                break
            second = find_start(buf, first + 4)
            if second < 0:
                if first > 0:
                    del buf[:first]
                break

            nal = bytes(buf[first:second])
            del buf[:second]
            if len(nal) < 5:
                continue
            nal_type = nal[4] & 0x1F
            if nal_type in (7, 8):  # SPS / PPS
                pending_headers.extend(nal)
            else:
                if pending_headers:
                    yield bytes(pending_headers) + nal
                    pending_headers.clear()
                else:
                    yield nal


def stream_camera(
    host: str,
    port: int,
    label: str,
    pattern: str,
    width: int,
    height: int,
    fps: int,
    duration: float,
    results: dict,
):
    cmd = [
        "ffmpeg",
        "-loglevel",
        "error",
        "-re",
        "-f",
        "lavfi",
        "-i",
        f"{pattern}=size={width}x{height}:rate={fps}",
        "-t",
        str(duration),
        "-c:v",
        "libx264",
        "-profile:v",
        "baseline",
        "-preset",
        "ultrafast",
        "-tune",
        "zerolatency",
        "-g",
        str(max(1, fps)),
        "-pix_fmt",
        "yuv420p",
        "-flush_packets",
        "1",
        "-f",
        "h264",
        "pipe:1",
    ]

    sock = None
    proc = None
    frames_sent = 0
    bytes_sent = 0
    try:
        deadline = time.time() + 10.0
        while True:
            try:
                sock = socket.create_connection((host, port), timeout=3.0)
                sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                break
            except OSError as exc:
                if time.time() >= deadline:
                    raise RuntimeError(f"Failed to connect to {host}:{port}: {exc}") from exc
                time.sleep(0.3)

        proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        for au in split_annex_b_access_units(proc.stdout):
            header = struct.pack(">I", len(au))
            sock.sendall(header + au)
            frames_sent += 1
            bytes_sent += len(au)

        results[port] = {
            "ok": frames_sent > 0,
            "label": label,
            "frames": frames_sent,
            "bytes": bytes_sent,
            "error": None if frames_sent > 0 else "no frames encoded",
        }
    except Exception as exc:
        results[port] = {
            "ok": False,
            "label": label,
            "frames": frames_sent,
            "bytes": bytes_sent,
            "error": str(exc),
        }
    finally:
        if proc is not None:
            proc.terminate()
            try:
                proc.wait(timeout=2)
            except subprocess.TimeoutExpired:
                proc.kill()
        if sock is not None:
            try:
                sock.close()
            except OSError:
                pass


def main() -> int:
    parser = argparse.ArgumentParser(description="Multi-port H.264 TCP test sender")
    parser.add_argument("--host", default="127.0.0.1", help="Target host IP (default: 127.0.0.1)")
    parser.add_argument("--ports", default="12345,12346,12347", help="Comma-separated TCP ports")
    parser.add_argument("--width", type=int, default=640)
    parser.add_argument("--height", type=int, default=360)
    parser.add_argument("--fps", type=int, default=15)
    parser.add_argument("--duration", type=float, default=12.0)
    args = parser.parse_args()

    ports: List[int] = [int(p.strip()) for p in args.ports.split(",") if p.strip()]
    patterns = ["testsrc2", "smptebars", "mandelbrot", "rgbtestsrc"]
    results = {}
    threads = []

    for idx, port in enumerate(ports):
        pattern = patterns[idx % len(patterns)]
        t = threading.Thread(
            target=stream_camera,
            args=(
                args.host,
                port,
                f"Cam{idx + 1}",
                pattern,
                args.width,
                args.height,
                args.fps,
                args.duration,
                results,
            ),
            daemon=True,
        )
        t.start()
        threads.append(t)

    for t in threads:
        t.join()

    all_ok = True
    for port in ports:
        info = results.get(port, {"ok": False, "error": "missing result"})
        print(f"port={port} ok={info['ok']} frames={info.get('frames', 0)} bytes={info.get('bytes', 0)} error={info.get('error')}")
        if not info["ok"]:
            all_ok = False

    return 0 if all_ok else 1


if __name__ == "__main__":
    sys.exit(main())
