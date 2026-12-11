# Which registry value names can Windows actually read? A value is read by name, so the name has to be stored
# in some Windows binary (ASCII or UTF-16). Scans ntoskrnl, drivers and system DLLs/EXEs of this Windows build.
import json, os, re, sys, mmap, platform
names = json.load(open(sys.argv[1]))
pats = {}
for n in names:
    pats[n] = [n.encode('ascii', 'ignore'), n.encode('utf-16-le')]
found = {n: [] for n in names}
roots = [r'C:\Windows\System32', r'C:\Windows\System32\drivers']
files = []
for r in roots:
    for f in os.listdir(r):
        if f.lower().endswith(('.sys', '.dll', '.exe')): files.append(os.path.join(r, f))
alt = re.compile(b'|'.join(re.escape(p) for v in pats.values() for p in v if len(p) >= 4), re.I)
low = {}
for n, ps in pats.items():
    for p in ps: low[p.lower()] = n
for f in files:
    try:
        with open(f, 'rb') as fh:
            if os.path.getsize(f) == 0: continue
            mm = mmap.mmap(fh.fileno(), 0, access=mmap.ACCESS_READ)
            hits = set(low.get(m.group(0).lower()) for m in alt.finditer(mm))
            for h in hits:
                if h and len(found[h]) < 4: found[h].append(os.path.basename(f))
            mm.close()
    except Exception as e:
        pass
ver = platform.version()
print('Windows', ver, 'files scanned:', len(files))
dead = sorted(n for n in names if not found[n])
for n in sorted(names): print(('READ BY ' + ','.join(found[n])) if found[n] else 'NOT FOUND', '|', n)
json.dump({'build': ver, 'dead': dead, 'found': found}, open('regscan-' + ver + '.json', 'w'))
print('NOT FOUND:', len(dead), 'of', len(names))
