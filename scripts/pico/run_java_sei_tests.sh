#!/usr/bin/env bash
# Compiles the pure-Java SEI parser sources shipped in the APK and runs the JVM unit test.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SRC="$ROOT/Assets/Plugins/Android/XRoboVideo/com/xrobotoolkit/video"
OUT="$(mktemp -d)"
javac -source 8 -target 8 -Xlint:-options -d "$OUT" \
  "$SRC/SeiFrameMeta.java" "$SRC/FrameMetaRing.java" "$SRC/H264SeiParser.java" \
  "$SRC/CalibBundleSei.java" "$SRC/CalibBundleDeduper.java" \
  "$ROOT/scripts/pico/java-tests/SeiParserJavaTest.java"
DATA="$ROOT/Assets/Editor/UrdfOverlay/TestData"
java -cp "$OUT" SeiParserJavaTest "$DATA/sei_golden_vectors.txt" "$DATA/sample_calib_bundle.json"
rm -rf "$OUT"
