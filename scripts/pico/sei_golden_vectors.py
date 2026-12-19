#!/usr/bin/env python3
"""
Independent reference encoder for pico-urdf-overlay protocol v1.1 H.264 SEI
(Type A per-frame joints + Type B CALIB_BUNDLE; see pico-urdf-overlay-protocol-v1.md).

Writes Assets/Editor/UrdfOverlay/TestData/sei_golden_vectors.txt (KEY=hex lines), the
single source of truth consumed by:
  - Assets/Editor/UrdfOverlay/UrdfOverlaySelfTest.cs (C#, Unity Editor)
  - scripts/pico/java-tests/SeiParserJavaTest.java (Java, JVM)

Usage: python3 scripts/pico/sei_golden_vectors.py
"""
import gzip
import os
import struct

UUID = bytes.fromhex("c05ce0e13d014ca1b0015e1f7a3e0001")
UUID_B = bytes.fromhex("c05ce0e13d014ca1b0015e1f7a3e0002")
ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
TEST_DATA = os.path.join(ROOT, "Assets", "Editor", "UrdfOverlay", "TestData")


def body(flags, port, calib_hash32, frame_seq, t_cam_ns, time_offset_us, positions):
    head = struct.pack(
        "<BBHIQqiHH",
        1,
        flags,
        port,
        calib_hash32,
        frame_seq,
        t_cam_ns,
        time_offset_us,
        len(positions),
        0,
    )
    assert len(head) == 32
    return head + b"".join(struct.pack("<f", p) for p in positions)


def ff_coded(value):
    out = bytearray()
    while value >= 255:
        out.append(0xFF)
        value -= 255
    out.append(value)
    return bytes(out)


def escape(rbsp):
    out = bytearray()
    zeros = 0
    for b in rbsp:
        if zeros >= 2 and b <= 3:
            out.append(3)
            zeros = 0
        out.append(b)
        zeros = zeros + 1 if b == 0 else 0
    return bytes(out)


def sei_nal(payload_type, payload, start_code=b"\x00\x00\x00\x01"):
    rbsp = ff_coded(payload_type) + ff_coded(len(payload)) + payload + b"\x80"
    return start_code + b"\x06" + escape(rbsp)


def protocol_sei(b, start_code=b"\x00\x00\x00\x01"):
    return sei_nal(5, UUID + b, start_code)


def calib_body(encoding, calib_hash32, json_bytes, uncompressed_len=None):
    payload = gzip.compress(json_bytes, compresslevel=9, mtime=0) if encoding == 1 else json_bytes
    n = len(json_bytes) if uncompressed_len is None else uncompressed_len
    return struct.pack("<BBHII", 1, encoding, 0, calib_hash32, n) + payload


def multi_message_sei(messages, start_code=b"\x00\x00\x00\x01"):
    """One SEI NAL carrying several sei_message()s [(payloadType, payload), ...]."""
    rbsp = b"".join(ff_coded(t) + ff_coded(len(p)) + p for t, p in messages) + b"\x80"
    return start_code + b"\x06" + escape(rbsp)


SPS = b"\x00\x00\x00\x01\x67\x42\xc0\x1f\xda\x01\x40\x16\xe8"
PPS = b"\x00\x00\x00\x01\x68\xce\x3c\x80"
IDR = b"\x00\x00\x00\x01\x65\x88\x84\x00\x33\xff"
P_SLICE = b"\x00\x00\x01\x41\x9a\x02\x04"


def main():
    vectors = {}
    # V1: escaping-heavy body (calib_hash32=1, frame_seq=1, t_cam_ns bytes 00 01 00 00 02 00 00 03).
    b1 = body(0x07, 12345, 0x00000001, 1, 0x0300000200000100, -2500, [0.0, 1.5, -0.25])
    vectors["V1_ESCAPED_IDR_AU"] = SPS + PPS + protocol_sei(b1) + IDR
    # V2: 60 joints -> payload 16 + 32 + 240 = 288 bytes (payloadSize 0xFF 0x21), 3-byte start codes.
    pos2 = [i * 0.01 - 0.3 for i in range(60)]
    b2 = body(0x05, 12346, 0x12345678, 4242, 1766106000123456789, 1000, pos2)
    vectors["V2_LARGE_3B_AU"] = protocol_sei(b2, b"\x00\x00\x01") + P_SLICE
    # V3: foreign SEIs first (recovery point type 6, unregistered with foreign UUID), then ours.
    foreign_uuid = bytes(16)
    b3 = body(0x01, 12347, 0xDEADBEEF, 77, 123, 0, [0.5])
    foreign = sei_nal(6, b"\x84") + sei_nal(5, foreign_uuid + b"\x00\x00\x00\x00")
    vectors["V3_MULTI_SEI_AU"] = foreign + protocol_sei(b3) + P_SLICE
    # V4: only a foreign-UUID unregistered SEI (must be ignored -> no metadata).
    vectors["V4_FOREIGN_ONLY_AU"] = sei_nal(5, bytes.fromhex("00112233445566778899aabbccddeeff") + b1) + P_SLICE
    # V5: legacy AU without any SEI.
    vectors["V5_NO_SEI_AU"] = SPS + PPS + IDR

    # Type B vectors use the sample CALIB_BUNDLE JSON (hash 0x12345678 from its calib_sha256).
    with open(os.path.join(TEST_DATA, "sample_calib_bundle.json"), "rb") as f:
        bundle_json = f.read()
    # B1: IDR AU = SPS, PPS, Type B gzip (separate NAL, payloadSize >= 255), Type A, IDR.
    b_gzip = calib_body(1, 0x12345678, bundle_json)
    assert len(UUID_B) + len(b_gzip) >= 255
    a_b1 = body(0x07, 12345, 0x12345678, 1001, 1766106000000000000, 0, [0.1] * 10)
    vectors["B1_GZIP_IDR_AU"] = SPS + PPS + sei_nal(5, UUID_B + b_gzip) + protocol_sei(a_b1) + IDR
    # B2: raw JSON (encoding 0) Type B + Type A as two messages inside ONE SEI NAL; hash with zero
    # bytes (0x03000000 -> LE 00 00 00 03) to force emulation prevention in the header.
    small_json = b'{"schema_version":1,"available":false,"reason":"no active calibration","calib_hash32":50331648}'
    b_raw = calib_body(0, 0x03000000, small_json)
    a_b2 = body(0x05, 12346, 0x03000000, 2002, 5, 0, [])
    vectors["B2_RAW_SAME_NAL_AU"] = SPS + PPS + multi_message_sei([(5, UUID_B + b_raw), (5, UUID + a_b2)]) + IDR
    # B3: uncompressed_len = 524289 (> 512 KiB) must be rejected without inflating.
    vectors["B3_OVERSIZE_AU"] = SPS + PPS + sei_nal(5, UUID_B + calib_body(1, 0x0BADF00D, bundle_json, 524289)) + IDR
    # B4: Type A clear (calib_available=0, calib_hash32=0) on a P frame.
    vectors["B4_CLEAR_AU"] = protocol_sei(body(0x01, 12345, 0, 1002, 6, 0, [0.0] * 10)) + P_SLICE

    os.makedirs(TEST_DATA, exist_ok=True)
    out_path = os.path.join(TEST_DATA, "sei_golden_vectors.txt")
    with open(out_path, "w") as f:
        f.write("# Generated by scripts/pico/sei_golden_vectors.py - do not edit by hand.\n")
        for name, data in vectors.items():
            f.write(f"{name}={data.hex()}\n")
        f.write(f"B_JSON_LEN={len(bundle_json)}\n")
        f.write(f"B_SMALL_JSON_LEN={len(small_json)}\n")
    for name, data in vectors.items():
        print(f"{name}: {len(data)} bytes")
    print(f"wrote {out_path}")


if __name__ == "__main__":
    main()
