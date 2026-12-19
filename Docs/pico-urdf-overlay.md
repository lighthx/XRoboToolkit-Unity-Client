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
4. External controls sit in `Canvas/CalibBar`, below the card and left of the grab handle:
   - `URDF ON/OFF` toggle, persisted in PlayerPrefs `UrdfOverlay.SkeletonEnabled`.
   - Badge such as `run-3aeb9ca7 · PASS`.

## Testing without headset or robot

```bash
# All Editor self-tests (existing regression suites + SEI/FK/projection/UI + offline E2E)
Unity -batchmode -nographics -projectPath . -buildTarget Android \
  -executeMethod UrdfOverlayTestRunner.RunAll -quit -logFile -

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
