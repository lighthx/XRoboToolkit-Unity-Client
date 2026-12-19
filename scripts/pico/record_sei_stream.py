#!/usr/bin/env python3
"""
Records a robot / replay-pusher video stream exactly as the headset receives it, for offline
validation in the Unity Editor (no headset needed).

The script listens like the Pico client ([u32_be len][Annex-B AU] on TCP 12345/12346/12347),
writes the raw framed stream to a capture file and prints per-AU SEI statistics
(protocol v1.1 Type A frame_seq / calib_hash32, Type B CALIB_BUNDLE presence).

Example (point the replay pusher at this machine's IP):
    python3 scripts/pico/record_sei_stream.py --port 12345 --seconds 20 --out /tmp/cap_12345.bin
Then validate in the Editor:
    XRBT_SEI_CAPTURE=/tmp/cap_12345.bin Unity -batchmode -projectPath . \
        -executeMethod UrdfOverlayOfflineValidator.Run -quit -logFile -
"""
import argparse
import socket
import struct
import time

UUID_A = bytes.fromhex("c05ce0e13d014ca1b0015e1f7a3e0001")
UUID_B = bytes.fromhex("c05ce0e13d014ca1b0015e1f7a3e0002")


def read_exact(sock, n):
    buf = bytearray()
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk:
            raise EOFError
        buf.extend(chunk)
    return bytes(buf)


def unescape(data):
    out = bytearray()
    zeros = 0
    for b in data:
        if zeros >= 2 and b == 3:
            zeros = 0
            continue
        out.append(b)
        zeros = zeros + 1 if b == 0 else 0
    return bytes(out)


def sei_summary(au):
    """Returns (frame_seq, calib_hash32, has_type_b) using a minimal Annex-B scan."""
    seq = None
    hash32 = None
    type_b = False
    i = 0
    starts = []
    while True:
        j = au.find(b"\x00\x00\x01", i)
        if j < 0:
            break
        starts.append(j + 3)
        i = j + 3
    for k, s in enumerate(starts):
        e = starts[k + 1] - 3 if k + 1 < len(starts) else len(au)
        if s >= len(au) or (au[s] & 0x1F) != 6:
            continue
        rbsp = unescape(au[s + 1:e].rstrip(b"\x00"))
        p = 0
        while p < len(rbsp) - 1:
            t = 0
            while rbsp[p] == 0xFF:
                t += 255
                p += 1
            t += rbsp[p]
            p += 1
            size = 0
            while rbsp[p] == 0xFF:
                size += 255
                p += 1
            size += rbsp[p]
            p += 1
            payload = rbsp[p:p + size]
            if t == 5 and payload[:16] == UUID_A and len(payload) >= 48:
                hash32, seq = struct.unpack_from("<IQ", payload, 16 + 4)
            elif t == 5 and payload[:16] == UUID_B:
                type_b = True
            p += size
    return seq, hash32, type_b


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=12345)
    ap.add_argument("--seconds", type=float, default=20.0)
    ap.add_argument("--out", required=True)
    args = ap.parse_args()

    srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    srv.bind(("0.0.0.0", args.port))
    srv.listen(1)
    print(f"listening on :{args.port} ...")
    conn, peer = srv.accept()
    print(f"connected from {peer[0]}")
    deadline = time.time() + args.seconds
    aus = sei = type_b = 0
    with open(args.out, "wb") as f:
        try:
            while time.time() < deadline:
                header = read_exact(conn, 4)
                (n,) = struct.unpack(">I", header)
                au = read_exact(conn, n)
                f.write(header + au)
                aus += 1
                seq, h, b = sei_summary(au)
                sei += 1 if seq is not None else 0
                type_b += 1 if b else 0
        except EOFError:
            pass
    conn.close()
    srv.close()
    print(f"wrote {args.out}: access_units={aus} type_a={sei} type_b={type_b}")


if __name__ == "__main__":
    main()
