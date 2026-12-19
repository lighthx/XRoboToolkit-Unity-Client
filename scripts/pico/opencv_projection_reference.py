#!/usr/bin/env python3
"""
Generates OpenCV reference projections used by the Unity Editor projection self-test
(Assets/Editor/UrdfOverlay/TestData/opencv_projection_reference.json).

Usage:
  uv run --with opencv-python-headless --with numpy python scripts/pico/opencv_projection_reference.py \
      > Assets/Editor/UrdfOverlay/TestData/opencv_projection_reference.json
"""
import numpy as np, cv2, json
pts = np.array([[0.05, -0.02, 1.0], [-0.4, 0.25, 1.2], [0.6, 0.35, 0.9], [-0.7, -0.45, 1.1], [0.0, 0.0, 2.0]], dtype=np.float64)
K = np.array([[610.0, 0, 640.0], [0, 605.0, 360.0], [0, 0, 1]])
rvec = np.zeros(3); tvec = np.zeros(3)
cases = {
  "plumb_bob4": [-0.12, 0.03, 0.001, -0.0008],
  "plumb_bob5": [-0.12, 0.03, 0.001, -0.0008, -0.004],
  "rational8": [0.3, -0.05, 0.0007, 0.0004, 0.01, 0.6, -0.04, 0.012],
  "rational12": [0.3, -0.05, 0.0007, 0.0004, 0.01, 0.6, -0.04, 0.012, 0.001, -0.0005, 0.0008, 0.0002],
  "rational14": [0.3, -0.05, 0.0007, 0.0004, 0.01, 0.6, -0.04, 0.012, 0.001, -0.0005, 0.0008, 0.0002, 0.01, -0.02],
}
out = {}
for name, d in cases.items():
    img, _ = cv2.projectPoints(pts, rvec, tvec, K, np.array(d))
    out[name] = {"D": d, "uv": img.reshape(-1, 2).tolist()}
Kf = np.array([[280.0, 0, 320.0], [0, 281.0, 240.0], [0, 0, 1]])
df = np.array([0.05, -0.01, 0.002, -0.0005])
fpts = np.array([[[0.05, -0.02, 1.0], [-0.4, 0.25, 0.5], [0.9, 0.6, 0.3], [-1.5, -0.8, 0.4], [0.0, 0.0, 2.0]]], dtype=np.float64)
img, _ = cv2.fisheye.projectPoints(fpts, rvec.reshape(1,1,3), tvec.reshape(1,1,3), Kf, df)
out["equidistant"] = {"D": df.tolist(), "uv": img.reshape(-1, 2).tolist()}
out["K"] = K.tolist()
out["fisheye_K"] = Kf.tolist()
out["points"] = pts.tolist()
out["fisheye_points"] = fpts.reshape(-1, 3).tolist()
out["opencv_version"] = cv2.__version__
print(json.dumps(out, indent=1))
