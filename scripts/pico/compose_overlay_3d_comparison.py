#!/usr/bin/env python3
"""Lays out the 3D URDF overlay comparison sheets from UrdfMeshOverlayComparison outputs.

Every overlay pixel comes from the Unity C# FK + UrdfGhostMesh mask + UrdfSilhouetteComposite render plus the
centerline / joint-marker layer (raw/*_overlay_rgba.png, raw/*_composite.png); this script only arranges panels
and prints labels / metrics.

usage: compose_overlay_3d_comparison.py <client-overlay-3d dir> <interop dir with head_frame0.png>
"""
import json
import os
import sys

from PIL import Image, ImageDraw, ImageFont

BG = (14, 17, 24)
FG = (235, 240, 245)
SUB = (150, 170, 190)
GREEN = (60, 220, 120)
RED = (255, 80, 80)
YELLOW = (255, 200, 40)
BLUE = (90, 160, 255)


def font(size):
    for path in ("/System/Library/Fonts/Helvetica.ttc", "/System/Library/Fonts/SFNS.ttf",
                 "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"):
        if os.path.exists(path):
            try:
                return ImageFont.truetype(path, size)
            except OSError:
                pass
    return ImageFont.load_default()


def tag(draw, xy, text, color, size=26):
    f = font(size)
    x, y = xy
    box = draw.textbbox((x + 30, y + 8), text, font=f)
    draw.rounded_rectangle((x, y, box[2] + 14, box[3] + 10), radius=8, fill=(10, 12, 18), outline=color, width=3)
    draw.ellipse((x + 10, y + (box[3] - y) // 2 - 2, x + 22, y + (box[3] - y) // 2 + 10), fill=color)
    draw.text((x + 30, y + 8), text, font=f, fill=FG)


def run_of(metrics, variant, port):
    for r in metrics["runs"]:
        if r["variant"] == variant and r["port"] == port:
            return r
    raise KeyError((variant, port))


def diff_panel(base, normal_rgba, injected_rgba):
    gray = base.convert("L").convert("RGB")
    gray = Image.blend(gray, Image.new("RGB", gray.size, (0, 0, 0)), 0.35)
    out = gray.copy()
    for rgba, color in ((normal_rgba, GREEN), (injected_rgba, RED)):
        alpha = rgba.split()[3].point(lambda a: min(255, int(a * 1.6)))
        out.paste(Image.new("RGB", gray.size, color), (0, 0), alpha)
    return out


def main():
    out_dir, interop = sys.argv[1], sys.argv[2]
    raw = os.path.join(out_dir, "raw")
    metrics = json.load(open(os.path.join(raw, "metrics.json")))
    img = lambda name: Image.open(os.path.join(raw, name)).convert("RGBA")

    # ---------------------------------------------------------------- head SBS normal vs injected
    width = 2400
    scale = width / 2560.0
    row_h = int(720 * scale)
    canvas = Image.new("RGB", (width + 40, 150 + 2 * (row_h + 70)), BG)
    d = ImageDraw.Draw(canvas)
    n45, i45 = run_of(metrics, "normal", 12345), run_of(metrics, "injected", 12345)
    d.text((20, 18), "Real G1 URDF Silhouette Overlay (C# FK + OpenCV-distortion arm mask + screen-space unified outline) - Head SBS 12345",
           font=font(34), fill=FG)
    d.text((20, 66),
           f"L #22D3EE / R #F97316 unified outline + soft contour shadow + 18% tint | centerline + joints "
           f"({n45.get('joint_markers', 0)} / {i45.get('joint_markers', 0)}) | interior seams "
           f"{n45.get('interior_seam_px', 0)} / {i45.get('interior_seam_px', 0)} px | no torso/head | "
           f"{metrics['graphics_device']} | GPU vs C# agreement {n45['gpu_cpu_agreement'] * 100:.1f}% / "
           f"{i45['gpu_cpu_agreement'] * 100:.1f}% | head-group lines: "
           f"{n45['skeleton_head_group_lines']} / {i45['skeleton_head_group_lines']}",
           font=font(22), fill=SUB)
    for row, (variant, run, color) in enumerate((("NORMAL", n45, GREEN), ("INJECTED", i45, RED))):
        y = 120 + row * (row_h + 70)
        comp = img(f"{variant.lower()}_12345_composite.png").convert("RGB").resize((width, row_h), Image.LANCZOS)
        canvas.paste(comp, (20, y + 50))
        d.text((20, y + 8),
               f"{variant}  {run['calib_hash32']}  frame_seq={run['frame_seq']}  meshes drawn={run['meshes_drawn']} "
               f"(culled {run['meshes_culled']})  triangles={run['triangles_drawn']}  Dex1 finger q=[{run['dex1_finger_m'][0]:.4f}, "
               f"{run['dex1_finger_m'][1]:.4f}] m (motor fallback)", font=font(24), fill=color)
        tag(d, (36, y + 64), f"{variant} LEFT EYE", color)
        tag(d, (36 + width // 2, y + 64), f"{variant} RIGHT EYE", color)
    canvas.save(os.path.join(out_dir, "head_sbs_3d_normal_vs_injected.png"))

    # ---------------------------------------------------------------- head zoom + wrists
    crop = (330, 400, 1030, 720)
    zw, zh = crop[2] - crop[0], crop[3] - crop[1]
    head_base = Image.open(os.path.join(interop, "head_frame0.png")).convert("RGB")
    n_rgba, i_rgba = img("normal_12345_overlay_rgba.png"), img("injected_12345_overlay_rgba.png")
    zoom_panels = [
        (img("normal_12345_composite.png").convert("RGB").crop(crop), f"NORMAL  {n45['calib_hash32']}", GREEN),
        (img("injected_12345_composite.png").convert("RGB").crop(crop), f"INJECTED  {i45['calib_hash32']}", RED),
        (diff_panel(head_base, n_rgba, i_rgba).crop(crop), "DIFF: GREEN=NORMAL  RED=INJECTED", YELLOW),
    ]
    zscale = 1.0
    gap = 20
    total_w = 3 * zw + 4 * gap
    ww = (total_w - 5 * gap) // 4
    wh = int(ww * 480 / 640)
    canvas = Image.new("RGB", (total_w, 110 + zh + 60 + wh + 72), BG)
    d = ImageDraw.Draw(canvas)
    shifts = metrics["dex1_base_shift_px"]
    l_shift = shifts.get("12345:left:left_dex1_base_link", {})
    r_shift = shifts.get("12345:left:right_dex1_base_link", {})
    d.text((gap, 14), "Real G1 Silhouette Overlay Detail: Head Left-Eye Grippers (Normal / Injected / Diff) & Wrist Cameras 12346 / 12347",
           font=font(32), fill=FG)
    d.text((gap, 60),
           f"Injected calibration moves the Dex1 base silhouettes: left d={l_shift.get('d', 0):.1f}px "
           f"(du={l_shift.get('du', 0):+.1f}, dv={l_shift.get('dv', 0):+.1f}) | right d={r_shift.get('d', 0):.1f}px "
           f"(du={r_shift.get('du', 0):+.1f}, dv={r_shift.get('dv', 0):+.1f}) | finger q from legacy motor rad: "
           f"q = clamp(-0.02 + 0.0080909 * q_motor, -0.02, 0.0245)", font=font(21), fill=SUB)
    for k, (panel, label, color) in enumerate(zoom_panels):
        x = gap + k * (zw + gap)
        canvas.paste(panel, (x, 110))
        tag(d, (x + 10, 120), label, color, size=22)
    y = 110 + zh + 20
    d.text((gap, y), "Wrist streams: unified Dex1 gripper silhouette (true 3D finger meshes + exact plumb_bob projection) over the two black fingers at the bottom",
           font=font(22), fill=FG)
    y += 40
    wrist = [("normal", 12346, "LEFT WRIST 12346 NORMAL", GREEN), ("injected", 12346, "LEFT WRIST 12346 INJECTED", RED),
             ("normal", 12347, "RIGHT WRIST 12347 NORMAL", GREEN), ("injected", 12347, "RIGHT WRIST 12347 INJECTED", RED)]
    for k, (variant, port, label, color) in enumerate(wrist):
        run = run_of(metrics, variant, port)
        x = gap + k * (ww + gap)
        panel = img(f"{variant}_{port}_composite.png").convert("RGB").resize((ww, wh), Image.LANCZOS)
        canvas.paste(panel, (x, y))
        tag(d, (x + 8, y + 8), label, color, size=19)
        hit = run.get("finger_dark_pixel_hit") or {}
        fb = hit.get("motor_fallback", [0, 0])
        legacy = hit.get("finger_q0_legacy", [0, 0])
        d.text((x, y + wh + 8), f"{run['calib_hash32']} agree {run['gpu_cpu_agreement'] * 100:.1f}%  meshes {run['meshes_drawn']}  joints {run.get('joint_markers', 0)}",
               font=font(18), fill=SUB)
        d.text((x, y + wh + 34), f"finger-on-black hit: fallback {fb[0] * 100:.0f}% / {fb[1] * 100:.0f}%  (q=0: {legacy[0] * 100:.0f}% / {legacy[1] * 100:.0f}%)",
               font=font(18), fill=SUB)
    canvas.save(os.path.join(out_dir, "head_zoom_and_wrists_3d_comparison.png"))
    print("wrote", os.path.join(out_dir, "head_sbs_3d_normal_vs_injected.png"))
    print("wrote", os.path.join(out_dir, "head_zoom_and_wrists_3d_comparison.png"))


if __name__ == "__main__":
    main()
