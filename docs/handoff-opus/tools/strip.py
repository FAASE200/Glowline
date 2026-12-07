"""Capture a small screen region for SECONDS and save a strip of frames (to see a UI animation).
usage: python -I strip.py SECONDS NAME x y w h [step]"""
import ctypes, ctypes.wintypes as wt, sys, time, os
import numpy as np
from PIL import Image
user32 = ctypes.windll.user32; gdi32 = ctypes.windll.gdi32; user32.SetProcessDPIAware()
secs = float(sys.argv[1]); name = sys.argv[2]; X, Y, W, H = map(int, sys.argv[3:7]); step = int(sys.argv[7]) if len(sys.argv) > 7 else 2
class BMIH(ctypes.Structure):
    _fields_ = [('biSize', wt.DWORD), ('biWidth', wt.LONG), ('biHeight', wt.LONG), ('biPlanes', wt.WORD), ('biBitCount', wt.WORD), ('biCompression', wt.DWORD), ('biSizeImage', wt.DWORD), ('biXPelsPerMeter', wt.LONG), ('biYPelsPerMeter', wt.LONG), ('biClrUsed', wt.DWORD), ('biClrImportant', wt.DWORD)]
hdc = user32.GetDC(0); mdc = gdi32.CreateCompatibleDC(hdc)
bi = BMIH(); bi.biSize = ctypes.sizeof(BMIH); bi.biWidth = W; bi.biHeight = -H; bi.biPlanes = 1; bi.biBitCount = 32
bits = ctypes.c_void_p(); dib = gdi32.CreateDIBSection(hdc, ctypes.byref(bi), 0, ctypes.byref(bits), None, 0); gdi32.SelectObject(mdc, dib)
buf = (ctypes.c_ubyte * (W * H * 4)).from_address(bits.value)
frames = []; times = []; t0 = time.perf_counter(); last = None
while time.perf_counter() - t0 < secs:
    gdi32.BitBlt(mdc, 0, 0, W, H, hdc, X, Y, 0x00CC0020)
    a = np.frombuffer(buf, dtype=np.uint8).reshape(H, W, 4)[:, :, :3][:, :, ::-1].copy()
    if last is None or not np.array_equal(a, last):
        frames.append(a); times.append(time.perf_counter() - t0)
    last = a
sig = [0] + [i for i in range(1, len(frames)) if np.abs(frames[i].astype(int) - frames[i - 1].astype(int)).mean() > 0.8]
frames = [frames[i] for i in sig][::step][:40]
cols = 2 if W > 200 else 20
out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'out', 'strip-' + name + '.png')
rows = (len(frames) + cols - 1) // cols
s = Image.new('RGB', (W * cols, H * rows), 'white')
for i, f in enumerate(frames): s.paste(Image.fromarray(f), ((i % cols) * W, (i // cols) * H))
s.save(out); print('distinct frames', len(times), 'span %.3f-%.3f' % (times[0], times[-1]) if times else '')
