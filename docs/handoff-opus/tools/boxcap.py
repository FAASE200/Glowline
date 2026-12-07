"""Local black-box detector.

Captures a screen region (default: whole primary screen) with GDI BitBlt into memory for N seconds,
then flags frames where a block of pixels drops to near black while the same pixels in the frames
around it (+-3) are clearly brighter. Flagged frames (and their neighbours) are saved as PNG.

usage: python -I boxcap.py SECONDS NAME [x y w h]
"""
import ctypes, ctypes.wintypes as wt, sys, time, os
import numpy as np
from PIL import Image

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32
user32.SetProcessDPIAware()

secs = float(sys.argv[1]); name = sys.argv[2]
if len(sys.argv) >= 7:
    X, Y, W, H = map(int, sys.argv[3:7])
else:
    X, Y, W, H = 0, 0, user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'out', 'boxcap-' + name)
os.makedirs(out, exist_ok=True)
for f in os.listdir(out):
    os.remove(os.path.join(out, f))

class BMIH(ctypes.Structure):
    _fields_ = [('biSize', wt.DWORD), ('biWidth', wt.LONG), ('biHeight', wt.LONG), ('biPlanes', wt.WORD),
                ('biBitCount', wt.WORD), ('biCompression', wt.DWORD), ('biSizeImage', wt.DWORD),
                ('biXPelsPerMeter', wt.LONG), ('biYPelsPerMeter', wt.LONG), ('biClrUsed', wt.DWORD),
                ('biClrImportant', wt.DWORD)]

hdc = user32.GetDC(0)
mdc = gdi32.CreateCompatibleDC(hdc)
bi = BMIH(); bi.biSize = ctypes.sizeof(BMIH); bi.biWidth = W; bi.biHeight = -H; bi.biPlanes = 1; bi.biBitCount = 32
bits = ctypes.c_void_p()
dib = gdi32.CreateDIBSection(hdc, ctypes.byref(bi), 0, ctypes.byref(bits), None, 0)
gdi32.SelectObject(mdc, dib)
buf = (ctypes.c_ubyte * (W * H * 4)).from_address(bits.value)

# Keep a downscaled luminance copy of every frame (factor 4) plus the full frame in a ring for saving.
S = 4
lums, times, fulls = [], [], {}
ring = []
keep = {}  # frame index -> full frame (candidates and their neighbours)
pending = 0
t0 = time.perf_counter(); print('start', time.strftime('%H:%M:%S'), '%.3f' % (time.time() % 60))
SRCCOPY = 0x00CC0020 | 0x40000000  # CAPTUREBLT
while time.perf_counter() - t0 < secs:
    gdi32.BitBlt(mdc, 0, 0, W, H, hdc, X, Y, SRCCOPY)
    a = np.frombuffer(buf, dtype=np.uint8).reshape(H, W, 4)
    small = a[::S, ::S, :3].astype(np.float32)
    lum = (0.114 * small[..., 0] + 0.587 * small[..., 1] + 0.299 * small[..., 2]).astype(np.uint8)
    i = len(lums)
    lums.append(lum)
    times.append(time.perf_counter() - t0)
    full = a[:, :, :3][:, :, ::-1].copy()
    ring.append((i, full))
    if len(ring) > 4: ring.pop(0)
    if i >= 3:
        ref = np.median(np.stack(lums[i - 3:i]), axis=0)
        if int(((lum < 10) & (ref > 30)).sum()) >= 60 and len(keep) < 60:
            for j, fr in ring: keep[j] = fr
            pending = 3
            continue
    if pending > 0:
        keep[i] = full
        pending -= 1
    if i % 120 == 0 and len(keep) < 70:
        keep[i] = full
n = len(lums)
fps = n / secs
L = np.stack(lums)
flags = []
# a frame is bad when >= 60 small pixels (in 8x8 blocks) are < 10 while neighbours (+-3, excluding +-0) median > 30
for i in range(3, n - 3):
    nb = np.concatenate([L[i - 3:i], L[i + 1:i + 4]])
    ref = np.median(nb, axis=0)
    dark = (L[i] < 10) & (ref > 30)
    cnt = int(dark.sum())
    if cnt >= 60:
        ys, xs = np.nonzero(dark)
        flags.append((i, times[i], cnt, int(xs.min()) * S + X, int(ys.min()) * S + Y, int(xs.max()) * S + X, int(ys.max()) * S + Y))
print(f'frames {n} fps {fps:.1f} flagged {len(flags)}')
for f in flags[:40]:
    print('  frame %d t=%.3fs darkpx=%d box=(%d,%d)-(%d,%d)' % f)
for j, fr in sorted(keep.items()):
    tag = 'BAD' if any(abs(j - f[0]) <= 1 for f in flags) else 'ok'
    Image.fromarray(fr).save(os.path.join(out, '%s_f%05d_%.3f.png' % (tag, j, times[j])))
with open(os.path.join(out, 'means.csv'), 'w') as fh:
    for j in range(n):
        fh.write('%.3f,%.2f\n' % (times[j], float(L[j].mean())))
