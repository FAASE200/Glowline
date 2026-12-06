import subprocess, time, os, sys, datetime
exe = sys.argv[1]; runs = int(sys.argv[2])
env = dict(os.environ, GLOWLINE_DATA_DIR=r'C:\Users\faaS\glowline-test')
log = r'C:\Users\faaS\glowline-test\log.txt'
res = []
for r in range(runs):
    subprocess.run(['powershell', '-Command', "Get-Process Glowline -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*Programs*' } | Stop-Process -Force"], capture_output=True); time.sleep(1.5)
    size = os.path.getsize(log)
    t0 = datetime.datetime.now()
    subprocess.Popen([exe], env=env)
    marks = {}
    while (datetime.datetime.now() - t0).total_seconds() < 25 and len(marks) < 3:
        time.sleep(0.03)
        with open(log, encoding='utf-8', errors='replace') as f:
            f.seek(size); text = f.read()
        for key in ('SMTC manager ready', 'visualizer: video opened', 'lyrics widths refreshed'):
            if key not in marks:
                for line in text.splitlines():
                    if key in line:
                        t = datetime.datetime.strptime(line[:23], '%Y-%m-%d %H:%M:%S.%f'); marks[key] = (t - t0).total_seconds() * 1000; break
    res.append(marks); print({k: round(v) for k, v in marks.items()})
subprocess.run(['powershell', '-Command', "Get-Process Glowline -ErrorAction SilentlyContinue | Where-Object { $_.Path -notlike '*Programs*' } | Stop-Process -Force"], capture_output=True)
