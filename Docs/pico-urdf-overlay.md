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
4. 3D mesh overlay (default since 1.2.0-urdf.2). `UrdfMeshOverlayRenderer` draws translucent URDF
   meshes of the `left_arm`, `right_arm`, `left_gripper` and `right_gripper` groups. The `torso` and `head`
   groups are never drawn.
   - Assets: `Assets/Resources/UrdfOverlay/g1_dex1_mesh_manifest.json` (the full manifest) and
     `g1_dex1_meshes.bytes` (XRM1 pack, 17 meshes, 68,752 triangles, raw URDF meters). Bake them with
     `XRBT_URDF_MESH_SRC=<dir with mesh_manifest.json> ... -executeMethod UrdfMeshAssetBaker.BakeBatch`.
     The OBJs are parsed by the baker, never by Unity's model importer, which would mirror X.
   - The CPU only builds `camera_from_mesh` (double-precision FK, then the inverse optical frame, then the
     visual origin and scale). `UrdfGhostMesh.shader` applies the exact OpenCV lens model in the vertex
     shader: plumb_bob or rational with prism and tilt, or equidistant. It then applies
     `image_rotation=180` and the SBS `uv_rect`, and writes into one RenderTexture the size of the video.
     A RawImage child of the overlay graphic displays it, with `raycastTarget=false`.
   - Per-vertex guards: z ≥ 4 cm; undistorted |x/z|, |y/z| ≤ 1.25 × the image half-extent; r inside the
     monotonic domain; radial factor > 0.2; d(r_d)/dr > 0; fisheye θ within its domain. Any triangle with
     an invalid vertex is dropped, and nothing is drawn outside its own view's rect.
   - Pass 0 is a depth-only Z-prepass. Pass 1 is the shell (`ZWrite Off`, `ZTest Equal`, Fresnel rim and
     silhouette band), so each pixel shades only its nearest surface.
   - High-contrast palette (since 1.2.0-urdf.3): `left_arm` and `left_gripper` use a fluorescent orange `#FF4500`
     fill, `right_arm` and `right_gripper` a magenta `#FF00A8` fill. Fill alpha is 0.36 for arms and 0.40 for
     grippers, with only mild shading (0.85–1.0), so the fill never looks grey. The outline is a sharp,
     near-opaque (alpha 0.95) Fresnel rim: `#FF7A00`/`#FF9E2C` on the left and `#FF4FD0`/`#FF80DF` on the right.
     Its shape comes from `_RimShape` = (band 0.58–0.74 in 1−|n·v|, Fresnel power 3, gain 0.55), and it
     stays crisp over white floors, silver links and black Dex1 fingers.
   - Active joint markers (`UrdfJointMarkerSet` + `UrdfJointMarkerGraphic`): every non-fixed joint whose
     child link is in `left_arm`, `right_arm`, `left_gripper` or `right_gripper` gets a marker, 18 on G1 + Dex1.
     `torso` and `head` joints never get one. Each marker sits at the joint origin, projected with the same
     C# OpenCV model (4 cm near plane, 1.25× frustum, distortion-domain guards, image bounds, pixel-center
     convention of the shader). It is drawn as a `#FFF500` disc with a white core and a dark ring, clipped
     to its own view rect. The marker layer is the last child of the overlay, so it draws above the shell. It
     has `raycastTarget=false` and shows and hides together with `URDF ON/OFF`.
   - The RT is rendered only when the displayed frame's SEI metadata, the bundle or the toggle changes.
     When the overlay is OFF the RT is released and nothing is rendered. The 2D skeleton remains as a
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

# Same, with a GPU (Metal): adds the UrdfGhostMesh shader checks (sub-pixel projection vs C#, Z-prepass, guards)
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
