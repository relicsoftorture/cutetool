"""Install data only from the pinned Southtowne revision. No batch files or binaries."""
import sys, json, os, zipfile, hashlib, io, shutil, tempfile, urllib.request, subprocess, uuid
from pathlib import Path
from tkinter import Tk, filedialog, messagebox
ROOT=Path(__file__).resolve().parent
REV='3b43465677ebd2f1033af810c7ec64c75a8948f1'
URL='https://codeload.github.com/southtowne/Kovaaks-Settings-Import/zip/'+REV
CATALOG=json.loads((ROOT/'manifest.json').read_text())
def blob(b):return hashlib.sha1(b'blob %d\0'%len(b)+b).hexdigest()
def digest(b):return hashlib.sha256(b).hexdigest()
def checked_archive(raw,manifest):
    out={}
    with zipfile.ZipFile(io.BytesIO(raw)) as z:
        for i in z.infolist():
            p=i.filename.partition('/')[2]
            if p not in manifest:continue
            if p in out or i.file_size>8*1024*1024: raise ValueError('Invalid member '+p)
            b=z.read(i)
            if blob(b)!=manifest[p]:raise ValueError('Unexpected asset version: '+p)
            out[p]=b
    if set(out)!=set(manifest):raise ValueError('Package incomplete. Nothing installed.')
    return out
def plan(root,cfg,assets,engine,palette):
    dest={}
    for path,b in assets.items():
        name=path.split('/')[-1]
        if path.startswith('Assets/Themes/'):f=root/'Saved/SaveGames/Themes'/name
        elif path.startswith('Assets/crosshairs/'):f=root/'crosshairs'/name
        elif path.startswith('Assets/sounds/'):f=root/'sounds'/name
        elif path=='Assets/Palette/'+palette+'/Palette.ini':f=cfg/'Palette.ini'
        elif path=='Engine/'+engine+'/Engine.ini':f=cfg/'Engine.ini'
        else:continue
        if f in dest:raise ValueError('Duplicate target')
        dest[f]=b
    dest[root/'Saved/SaveGames/Themes/Orbit.json']=(ROOT/'Orbit.json').read_bytes()
    return dest
def atomic(p,b):
    p.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=p.parent,delete=False) as t:
        temp=Path(t.name)
        t.write(b)
    try:os.replace(temp,p)
    finally:temp.unlink(missing_ok=True)
def read(p):return p.read_bytes() if p.exists() else None
def check(p):
    for q in [p,*p.parents]:
        if q.is_symlink() or (q.exists() and getattr(q.stat(follow_symlinks=False),'st_file_attributes',0)&1024):
            raise ValueError('Linked path refused: '+str(q))
def apply(dest,folder):
    rows={}
    folder.mkdir(parents=True,exist_ok=False)
    for p,b in dest.items():
        check(p)
        original=read(p)
        if original==b:continue
        key=str(len(rows))
        if original is not None:atomic(folder/key,original)
        rows[str(p)]=[digest(b),key if original is not None else None,digest(original) if original is not None else None]
    atomic(folder/'changes.json',json.dumps(rows,indent=2).encode())
    try:
        for p,b in dest.items():
            if str(p) not in rows:continue
            orig=read(p)
            if (digest(orig) if orig is not None else None)!=rows[str(p)][2]:raise ValueError('File changed: '+str(p))
            atomic(p,b)
    except Exception:
        undo(folder,set(dest));raise
    return len(rows)
def undo(folder,allowed):
    skipped=0
    for name,(expected,key,oldhash) in json.loads((folder/'changes.json').read_text()).items():
        p=Path(name)
        if p not in allowed or (key is not None and not key.isdecimal()):raise ValueError('Invalid backup path')
        check(p)
        current=read(p)
        if (digest(current) if current is not None else None)==oldhash:continue
        if current is None or digest(current)!=expected:skipped+=1;continue
        if key is None:p.unlink()
        else:
            prev=(folder/key).read_bytes()
            if digest(prev)!=oldhash:raise ValueError('Backup damaged')
            atomic(p,prev)
    return skipped
def choose(label,options):
    from tkinter.simpledialog import askstring
    answer=askstring('Southtowne import',label+'\n'+', '.join(options)+'\nType one name. Keep preserves your file.',initialvalue='Keep')
    if answer is None:raise SystemExit
    for v in options:
        if v.casefold()==answer.strip().casefold():return v
    raise ValueError('Unknown choice')
def main(mode):
    base=Path(os.environ['LOCALAPPDATA'])
    cfg=base/'FPSAimTrainer/Saved/Config/WindowsNoEditor'
    backups=base/'CuteOS/Kovaaks'
    if 'fpsaimtrainer' in subprocess.check_output(['tasklist.exe','/fo','csv'],encoding='utf-8',errors='ignore').lower():raise ValueError('Close KovaaK’s first.')
    start=Path(os.environ['ProgramFiles(x86)'])/'Steam/steamapps/common/FPSAimTrainer'
    sel=filedialog.askdirectory(title='Choose the Steam FPSAimTrainer game folder',initialdir=str(start if start.exists() else start.parent))
    if not sel:return
    root=Path(sel)
    if (root/'FPSAimTrainer').is_dir():root=root/'FPSAimTrainer'
    if root.name.lower()!='fpsaimtrainer' or not (root/'Content').is_dir() or not (root/'Binaries').is_dir():raise ValueError('Choose the installed FPSAimTrainer folder.')
    check(root);check(cfg);check(backups)
    if mode=='undo':
        sel=filedialog.askdirectory(initialdir=str(backups),title='Choose a backup to restore')
        if not sel:return
        folder=Path(sel)
        if folder.parent!=backups:raise ValueError('Use the original CuteOS backup folder.')
        check(folder)
        allowed=set(plan(root,cfg,CATALOG,'Performance','Plague'))
        if messagebox.askyesno('Restore','Restore this import? Later file edits will be skipped.'):
            messagebox.showinfo('Restore','Changed files skipped: '+str(undo(folder,allowed)))
        return
    assets={};engine=palette='Keep'
    if mode=='full':
        engine=choose('Engine.ini',['Keep','Performance','Quality','Input-Related'])
        palette=choose('Palette.ini',['Keep','MattyOW','Plague','Sencky'])
        if not messagebox.askyesno('Southtowne import','Download 35 themes, 67 crosshairs, 38 sounds and settings from GitHub? Only selected INIs will be installed.'):return
        with urllib.request.urlopen(URL,timeout=40) as r:raw=r.read(16*1024*1024)
        assets=checked_archive(raw,CATALOG)
    dest=plan(root,cfg,assets,engine,palette)
    folder=backups/uuid.uuid4().hex
    if not messagebox.askyesno('Review',f'{len(dest)} files including Orbit. Existing files are backed up.\nEngine: {engine}\nPalette: {palette}\n{root}\n{cfg}\nContinue?'):return
    count=apply(dest,folder)
    messagebox.showinfo('KovaaK’s',f'Updated {count} files. Choose Orbit in game.\nBackup: {folder}')
if __name__=='__main__':
    Tk().withdraw()
    try:main(sys.argv[1] if len(sys.argv)>1 else 'orbit')
    except Exception as e:messagebox.showerror('KovaaK’s',str(e))
