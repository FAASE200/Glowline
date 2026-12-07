"""Which video frame is on screen? Launches the exe with the test data, records a video-only screen region
around the predicted loop restarts and matches every captured frame to a frame of the decoded video.
The visualizer must show the video stretched over the whole 1920x1080 screen.
usage: python -I framematch.py EXE GRAY(192x108 raw frames) NAME [restarts] [exe args...]"""
import ctypes, ctypes.wintypes as wt, sys, time, os, subprocess, datetime
import numpy as np
exe, gray, name = sys.argv[1:4]; real = float(os.environ.get('REAL_LEN', '0')); restarts = int(sys.argv[4]) if len(sys.argv) > 4 else 2; extra = sys.argv[5:]
V = np.fromfile(gray, np.uint8).reshape(-1, 108, 192).astype(np.float32)
X, Y, W, H = 1500, 130, 400, 240
vr = V[:, Y // 10:(Y + H) // 10, X // 10:(X + W) // 10]
vr = (vr - vr.mean(axis=(1, 2), keepdims=True)); vr /= np.sqrt((vr ** 2).sum(axis=(1, 2), keepdims=True))
user32 = ctypes.windll.user32; gdi32 = ctypes.windll.gdi32; user32.SetProcessDPIAware()
log = r'C:\Users\faaS\glowline-test\log.txt'
kill = "Get-Process Glowline -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*Programs*' } | Stop-Process -Force"
subprocess.run(['powershell', '-Command', kill], capture_output=True); time.sleep(1)
size = os.path.getsize(log)
subprocess.Popen([exe] + extra, env=dict(os.environ, GLOWLINE_DATA_DIR=r'C:\Users\faaS\glowline-test'))
opened = None
while opened is None:
    time.sleep(0.05)
    with open(log, encoding='utf-8', errors='replace') as f:
        f.seek(size); txt = f.read()
    for line in txt.splitlines():
        if 'visualizer video: length' in line:
            opened = datetime.datetime.strptime(line[:23], '%Y-%m-%d %H:%M:%S.%f')
            length = float(line.split('length ')[1].split('s')[0].replace(',', '.'))
time.sleep(3)
real = real or length
subprocess.run(['powershell', '-ExecutionPolicy', 'Bypass', '-File', os.path.join(os.path.dirname(__file__), 'front.ps1')], capture_output=True)
class BMIH(ctypes.Structure):
    _fields_ = [('biSize', wt.DWORD), ('biWidth', wt.LONG), ('biHeight', wt.LONG), ('biPlanes', wt.WORD), ('biBitCount', wt.WORD), ('biCompression', wt.DWORD), ('biSizeImage', wt.DWORD), ('biXPelsPerMeter', wt.LONG), ('biYPelsPerMeter', wt.LONG), ('biClrUsed', wt.DWORD), ('biClrImportant', wt.DWORD)]
hdc = user32.GetDC(0); mdc = gdi32.CreateCompatibleDC(hdc)
bi = BMIH(); bi.biSize = ctypes.sizeof(BMIH); bi.biWidth = W; bi.biHeight = -H; bi.biPlanes = 1; bi.biBitCount = 32
bits = ctypes.c_void_p(); dib = gdi32.CreateDIBSection(hdc, ctypes.byref(bi), 0, ctypes.byref(bits), None, 0); gdi32.SelectObject(mdc, dib)
buf = (ctypes.c_ubyte * (W * H * 4)).from_address(bits.value)
n = len(V); bad_total = 0
for k in range(1, restarts + 1):
    cut = opened + datetime.timedelta(seconds=real * k)
    while datetime.datetime.now() < cut - datetime.timedelta(seconds=0.9): time.sleep(0.01)
    seq = []; last = None; ts = []
    while datetime.datetime.now() < cut + datetime.timedelta(seconds=0.9):
        gdi32.BitBlt(mdc, 0, 0, W, H, hdc, X, Y, 0x00CC0020)
        a = np.frombuffer(buf, dtype=np.uint8).reshape(H, W, 4)
        if last is not None and np.array_equal(a, last): continue
        last = a.copy(); ts.append(time.perf_counter())
        g = (0.114 * a[..., 0] + 0.587 * a[..., 1] + 0.299 * a[..., 2]).astype(np.float32)
        s = g.reshape(H // 10, 10, W // 10, 10).mean(axis=(1, 3))
        mean = s.mean(); s = s - mean; norm = np.sqrt((s ** 2).sum())
        if norm < 1e-3: seq.append(('BLACK', mean)); continue
        c = (vr * (s / norm)).sum(axis=(1, 2))
        seq.append((int(c.argmax()), round(float(c.max()), 3)))
    idx = [f for f, _ in seq]
    print('restart %d:' % k, ' '.join(str(i) for i in idx))
    # expected: consecutive frames modulo n; report jumps
    jumps = []
    for a_, b_ in zip(idx, idx[1:]):
        if 'BLACK' in (a_, b_): jumps.append((a_, b_)); continue
        step = (b_ - a_) % n
        if step > 2: jumps.append((a_, b_))
    holds = [round((b - a) * 1000) for a, b in zip(ts, ts[1:])]
    print('   longest hold (ms): %d, holds around the seam:' % max(holds[2:-2]), [h for (f, _), h in zip(seq, holds) if f in (n - 3, n - 2, n - 1, 0, 1, 2, 'BLACK')])
    print('   jumps/repeats:', jumps, ' low-confidence:', [x for x in seq if x[0] != 'BLACK' and x[1] < 0.9][:5])
    bad_total += len(jumps)
print('TOTAL jumps', bad_total)
subprocess.run(['powershell', '-Command', kill], capture_output=True)
