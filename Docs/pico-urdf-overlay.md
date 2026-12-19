# Pico URDF calibration overlay (protocol v1.1, SEI only)

The headset draws the robot's URDF skeleton, joint markers and wrist RGB axis triads on top of
each floating camera window (`12345` head SBS, `12346` left wrist, `12347` right wrist). Everything
arrives inside the existing H.264 video streams. No extra port is used.

| SEI | UUID | When | Content |
|---|---|---|---|
| Type A | `c05ce0e1-3d01-4ca1-b001-5e1f7a3e0001` | every AU | `FrameJointMeta`: frame_seq, calib_hash32, flags, joint positions |
| Type B | `c05ce0e1-3d01-4ca1-b001-5e1f7a3e0002` | IDR AUs | `CALIB_BUNDLE` JSON (raw or gzip, ≤ 512 KiB inflated) |

## Runtime pipeline

1. `Assets/Plugins/Android/XRoboVideo/com/xrobotoolkit/video/SeiMediaDecoder.java` replaces the vendor
   `com.picovr.robotassistantlib.MediaDecoder`. It runs one persistent TCP listener per port, which
   accepts reconnects and lets a newer sender replace the current one. It decodes through MediaCodec,
   a SurfaceTexture, and an OES→2D FBO blit into the Unity texture. The blit runs on the Unity GL thread.
2. Each AU is parsed for Type A and Type B: Annex-B scan, RBSP unescape, and 0xFF-extended sizes.
   - Type A: `presentationTimeUs = frame_seq`, and the metadata goes into a 64-entry PTS ring.
     After `updateTexImage()`, the PTS comes from `SurfaceTexture.getTimestamp()/1000`. The metadata is
     looked up by exact PTS, so each texture is bound to its own frame's joints, even when frames are dropped.
   - Type B: the decoder skips any `calib_hash32` it has already seen (O(1) check). Otherwise it checks
     the size limit, inflates the payload and queues it for Unity, where the bundles are cached by hash.
   - Legacy streams with no SEI decode as before, using an internal increasing PTS. No overlay is drawn
     and the badge shows `Calib: N/A`.
3. `CalibrationOverlayController` picks the bundle that matches the Type A `calib_hash32` of the frame
   on screen. It then runs FK (`UrdfForwardKinematics`) and the OpenCV-compatible projection
   (`CameraProjectionModel`, with near-plane, distortion-domain and image clipping), and fills
   `CalibrationOverlayGraphic`. This graphic is a sibling of `VideoImage` with `raycastTarget = false`
   and copies its aspect-fit rect.
   - When a frame references a hash whose bundle has not arrived yet, the window shows `Calib: waiting IDR`
     and draws nothing.
   - `calib_available=0` together with `calib_hash32=0` shows `Calib: N/A`.
4. 3D URDF overlay (default since 1.2.0-urdf.2; unified silhouette style since 1.2.0-urdf.3 / versionCode 16).
   It is built from the meshes of the `left_arm`, `right_arm`, `left_gripper` and `right_gripper` groups.
   The `torso` and `head` groups are never loaded or drawn. Rendering has three layers:
   - Assets: `Assets/Resources/UrdfOverlay/g1_dex1_mesh_manifest.json` (the full manifest) and
     `g1_dex1_meshes.bytes` (XRM1 pack, 17 meshes, 68,752 triangles, raw URDF meters). Bake them with
     `XRBT_URDF_MESH_SRC=<dir with mesh_manifest.json> ... -executeMethod UrdfMeshAssetBaker.BakeBatch`.
     The OBJs are parsed by the baker, never by Unity's model importer, which would mirror X.
   - Layer 1, arm mask (`UrdfGhostMesh.shader`, pass `URDF_MASK`). The CPU only builds `camera_from_mesh`
     (double-precision FK, then the inverse optical frame, then the visual origin and scale). The vertex
     shader applies the exact OpenCV lens model: plumb_bob or rational with prism and tilt, or equidistant.
     It then applies `image_rotation=180` and the SBS `uv_rect`. Each link is drawn once, flat and unlit,
     into a video-sized MSAA mask RT with `ZWrite On` and `ZTest LEqual`. Left arm + left gripper write
     R=1, and right arm + right gripper write G=1. B holds the nearest depth (z / 2.5 m). All links of one
     side become one seamless region, with no per-link seams, screw holes or inner wall lines.
   - Per-vertex guards: z ≥ 4 cm; undistorted |x/z|, |y/z| ≤ 1.25 × the image half-extent; r inside the
     monotonic domain; radial factor > 0.2; d(r_d)/dr > 0; fisheye θ within its domain. Any triangle with
     an invalid vertex is dropped. Fragments outside their own view's rect are discarded, so each SBS eye
     only writes its own half of the mask.
   - Layer 2, silhouette composite (`UrdfSilhouetteComposite.shader`, pass `URDF_SILHOUETTE`). A
     `CommandBuffer.Blit` turns the mask into the final straight-alpha overlay RT, which is mipmapped and
     trilinear for clean minification in the headset. `RenderTexture.active` is restored afterwards. Inside
     a side, it draws one flat light tint (alpha 0.18). Outside the whole side silhouette, it draws a crisp
     outline (alpha 0.95, smoothstep anti-aliased): electric cyan `#22D3EE` for the left side and warm
     orange `#F97316` for the right. The outline comes from a disc dilation of the mask (25 taps, or 53 near
     an edge). A soft dark contour shadow (`#05080C`, alpha 0.34, ~1 unit) sits under and just outside it.
     Where the two sides touch, the nearer side owns the boundary, judged from the mask depth. Every
     neighbourhood tap is clamped to its own view rect, so there is no false line at the SBS mid line or
     along the image border.
   - Sizes are in units of the 800 × 450 reference video rect: outline 2.4, shadow 1.0, centerline 1.6,
     marker disc radius 3.0 inside a 1.2-unit dark ring, white center dot 0.9. The RT scale is
     `max(w/800, h/450)` pixels per unit: 3.2 for the head SBS RT and 1.07 for a wrist RT.
   - Layer 3, centerline and joint markers (`UrdfJointMarkerSet` + `UrdfJointMarkerGraphic`). The joint set
     is every non-fixed joint whose child link is in an arm or gripper group: 18 on G1 + Dex1, never `torso`
     or `head`. Each joint links to its nearest active ancestor in the set, walking up through fixed joints,
     which gives the chain shoulder → elbow → wrist → Dex1 fingers. The chain starts at `shoulder_pitch`, so
     no line ever reaches the torso. Each link is subdivided 8× in 3D and projected with the exact C#
     OpenCV model (4 cm near plane, 1.25× frustum, distortion-domain guards, the shader's pixel-center
     convention). The lines therefore bend with the lens distortion, and they are clipped to their own
     view rect. Joint dots are drawn only when the joint origin lands inside the image. Each dot has a sharp
     dark ring, a saturated cyan or orange disc and a fine white center dot. All edges are feathered, giving
     a linear 0.8-unit alpha ramp. The layer is the last child of the overlay, has `raycastTarget=false`,
     and shows and hides together with `URDF ON/OFF`.
   - Both RTs are rendered only when the displayed frame's SEI metadata, the bundle or the toggle changes.
     When the overlay is OFF both RTs are released and nothing is rendered. The 2D skeleton remains as a
     fallback when there is no GPU, no mesh pack or no shader. It also hides `torso`/`head`/leg edges and
     clips segments to the same 4 cm and 1.25× frustum, which removes the old NORMAL left-eye diagonal
     `torso_link → d435_link`.
   - Dex1: live streams send `*_dex1_finger_joint_1` in meters. Legacy MCAPs send `*_dex1_motor_joint`
     in radians, which leaves the finger joint at `sei_index=-1`. For those, FK uses
     `clamp(-0.02 + 0.00809090909090909·q_motor, -0.02, 0.0245)` and the mimic `*_2` follows.
5. External controls sit in `Canvas/CalibBar`, below the card and left of the grab handle:
   - `URDF ON/OFF` toggle, persisted in PlayerPrefs `UrdfOverlay.SkeletonEnabled`.
   - Badge such as `run-3aeb9ca7 · PASS`.

## Testing without headset or robot

```bash
# All Editor self-tests (existing regression suites + SEI/FK/projection/UI + offline E2E)
Unity -batchmode -nographics -projectPath . -buildTarget Android \
  -executeMethod UrdfOverlayTestRunner.RunAll -quit -logFile -

# Same, with a GPU (Metal): adds the mask + silhouette shader checks (sub-pixel projection vs C#, depth test,
# zero interior seams, outline/shadow profile, depth ownership, SBS mid-line isolation, guards)
Unity -batchmode -projectPath . -buildTarget Android -executeMethod UrdfOverlayTestRunner.RunAll -quit -logFile -

# Real G1 3D overlay re-run + comparison sheets
XRBT_URDF_INTEROP_DIR=<interop dir> XRBT_URDF_3D_OUT=<out dir> Unity -batchmode -projectPath . -buildTarget Android \
  -executeMethod UrdfMeshOverlayComparison.Run -quit
python3 scripts/pico/compose_overlay_3d_comparison.py <out dir> <interop dir>

# Java decoder sources on the JVM (same golden vectors as C#)
scripts/pico/run_java_sei_tests.sh

# Offline E2E with your own bundle (renders PNGs + report.json to Builds/UrdfOverlayOffline)
XRBT_CALIB_BUNDLE_JSON=/path/bundle.json Unity -batchmode ... -executeMethod UrdfOverlayOfflineValidator.Run -quit

# Replay a real stream: record what the headset would receive, then validate it in the Editor
python3 scripts/pico/record_sei_stream.py --port 12345 --seconds 20 --out /tmp/cap.bin
XRBT_SEI_CAPTURE=/tmp/cap.bin Unity -batchmode ... -executeMethod UrdfOverlayOfflineValidator.Run -quit
```

In Editor Play Mode, each floating window listens on its port with a managed SEI-only receiver
(`ManagedSeiStreamReceiver`). Point a replay pusher at the Mac's IP and the skeleton overlay, the
badge and calib_hash32 hot switching all work over a dark placeholder frame. The Editor does not
decode H.264 pixels.

Golden vectors: `scripts/pico/sei_golden_vectors.py` writes `Assets/Editor/UrdfOverlay/TestData/sei_golden_vectors.txt`.
OpenCV references: `scripts/pico/opencv_projection_reference.py` writes `opencv_projection_reference.json`.
