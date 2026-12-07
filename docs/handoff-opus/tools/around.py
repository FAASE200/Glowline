"""Launch the Debug/installed build with the test data, wait for the first loop restart, and keep every frame
of a region from 2 s before to 2 s after it. Then flag frames where pixels get darker than in both the
frame before and the frame after (a one-off dark flash), with relative thresholds that work on dark video.
usage: python -I around.py EXE NAME x y w h [restarts]"""
import ctypes, ctypes.wintypes as wt, sys, time, os, subprocess, datetime
import numpy as np
from PIL import Image
exe, name = sys.argv[1], sys.argv[2]; X, Y, W, H = map(int, sys.argv[3:7]); restarts = int(sys.argv[7]) if len(sys.argv) > 7 else 1
extra = sys.argv[8:] 
user32 = ctypes.windll.user32; gdi32 = ctypes.windll.gdi32; user32.SetProcessDPIAware()
log = r'C:\Users\faaS\glowline-test\log.txt'
subprocess.run(['powershell','-Command',"Get-Process Glowline -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*Programs*' } | Stop-Process -Force"], capture_output=True); time.sleep(1)
size = os.path.getsize(log)
subprocess.Popen([exe] + extra, env=dict(os.environ, GLOWLINE_DATA_DIR=r'C:\Users\faaS\glowline-test'))
opened = None; length = None
while opened is None:
    time.sleep(0.05)
    with open(log, encoding='utf-8', errors='replace') as f:
        f.seek(size); txt = f.read()
    for line in txt.splitlines():
        if 'visualizer video: length' in line:
            opened = datetime.datetime.strptime(line[:23], '%Y-%m-%d %H:%M:%S.%f')
            length = float(line.split('length ')[1].split('s')[0].replace(',', '.'))
            speed = float(line.split('speed ')[1].split('x')[0].replace(',', '.'))
time.sleep(4)
subprocess.run(['powershell', '-ExecutionPolicy', 'Bypass', '-File', os.path.join(os.path.dirname(__file__), 'front.ps1')], capture_output=True)
class BMIH(ctypes.Structure):
    _fields_ = [('biSize', wt.DWORD), ('biWidth', wt.LONG), ('biHeight', wt.LONG), ('biPlanes', wt.WORD), ('biBitCount', wt.WORD), ('biCompression', wt.DWORD), ('biSizeImage', wt.DWORD), ('biXPelsPerMeter', wt.LONG), ('biYPelsPerMeter', wt.LONG), ('biClrUsed', wt.DWORD), ('biClrImportant', wt.DWORD)]
hdc = user32.GetDC(0); mdc = gdi32.CreateCompatibleDC(hdc)
bi = BMIH(); bi.biSize = ctypes.sizeof(BMIH); bi.biWidth = W; bi.biHeight = -H; bi.biPlanes = 1; bi.biBitCount = 32
bits = ctypes.c_void_p(); dib = gdi32.CreateDIBSection(hdc, ctypes.byref(bi), 0, ctypes.byref(bits), None, 0); gdi32.SelectObject(mdc, dib)
buf = (ctypes.c_ubyte * (W * H * 4)).from_address(bits.value)
out = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'out', 'around-' + name); os.makedirs(out, exist_ok=True)
for f in os.listdir(out): os.remove(os.path.join(out, f))
period = length / speed
total_bad = 0
for k in range(1, restarts + 1):
    cut = opened + datetime.timedelta(seconds=period * k)
    while datetime.datetime.now() < cut - datetime.timedelta(seconds=1.5): time.sleep(0.01)
    frames, times = [], []
    end = cut + datetime.timedelta(seconds=1.5)
    while datetime.datetime.now() < end:
        gdi32.BitBlt(mdc, 0, 0, W, H, hdc, X, Y, 0x00CC0020)
        a = np.frombuffer(buf, dtype=np.uint8).reshape(H, W, 4)[:, :, :3].copy()
        if frames and np.array_equal(a, frames[-1]): continue
        frames.append(a); times.append((datetime.datetime.now() - cut).total_seconds())
    L = [f.astype(np.int16).sum(axis=2) // 3 for f in frames]
    bad = []
    for i in range(1, len(L) - 1):
        ref = np.minimum(L[i - 1], L[i + 1])
        drop = (ref - L[i])
        mask = (drop > 12) & (L[i] < ref * 0.6)
        n = int(mask.sum())
        if n > 400:
            ys, xs = np.nonzero(mask)
            bad.append((i, times[i], n, xs.min() + X, ys.min() + Y, xs.max() + X, ys.max() + Y))
    total_bad += len(bad)
    near_t = [t for t in times if -0.4 <= t <= 0.6]
    gaps = [round((b - a) * 1000) for a, b in zip(near_t, near_t[1:])]
    print('   frame gaps near cut (ms):', gaps)
    print('restart %d: %d distinct frames, flagged %d' % (k, len(frames), len(bad)))
    for b in sorted(bad, key=lambda b: -b[2])[:6]: print('   frame %d t=%+.3f px=%d box=(%d,%d)-(%d,%d)' % b, (cut + datetime.timedelta(seconds=b[1])).strftime('%H:%M:%S.%f')[:-3])
    for b in sorted(bad, key=lambda b: -b[2])[:4]:
        for j in (b[0] - 1, b[0], b[0] + 1):
            Image.fromarray(frames[j][:, :, ::-1]).save(os.path.join(out, 'r%d_f%04d_%+.3f%s.png' % (k, j, times[j], '_BAD' if j == b[0] else '')))
    # also the frames right around the cut
    near = [i for i, t in enumerate(times) if -0.12 <= t <= 0.35]
    for j in near[::2]:
        Image.fromarray(frames[j][:, :, ::-1]).save(os.path.join(out, 'r%d_cut_%04d_%+.3f.png' % (k, j, times[j])))
print('TOTAL flagged', total_bad)
subprocess.run(['powershell','-Command',"Get-Process Glowline -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*Programs*' } | Stop-Process -Force"], capture_output=True)
