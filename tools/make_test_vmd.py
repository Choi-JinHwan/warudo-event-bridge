"""Generate a small test VMD (MMD motion) file: arms swing for 10 seconds.

Usage: python make_test_vmd.py <output.vmd>
"""
import struct, math, sys
out = sys.argv[1]
def sj(s, n): b = s.encode('shift_jis'); return b[:n] + b'\0' * (n - len(b[:n]))
interp = bytes(([20]*8 + [107]*8) * 4)
def quat_z(deg):
    r = math.radians(deg) / 2; return (0.0, 0.0, math.sin(r), math.cos(r))
frames = []
for i, f in enumerate(range(0, 301, 30)):
    a = 60 if i % 2 == 0 else 10
    frames.append(("左腕", f, (0,0,0), quat_z(a)))
    frames.append(("右腕", f, (0,0,0), quat_z(-a)))
    frames.append(("センター", f, (0, 0.5 if i % 2 else 0, 0), (0,0,0,1)))
data = sj("Vocaloid Motion Data 0002", 30) + sj("TestModel", 20) + struct.pack("<I", len(frames))
for name, f, p, q in frames:
    data += sj(name, 15) + struct.pack("<I3f4f", f, *p, *q) + interp
data += struct.pack("<IIIII", 0, 0, 0, 0, 0)
open(out, "wb").write(data); print("wrote", len(data), "bytes")
