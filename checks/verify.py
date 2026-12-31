import sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'PUPPYTOOL'))
import tempfile,io,zipfile,json,os
from pathlib import Path
import Kovaaks as k, TransferLikes as t
from unittest.mock import patch
data=json.loads(Path(k.ROOT/'Orbit.json').read_text())
assert len({tuple(v.values()) for key,v in data.items() if key.startswith(('enemyHeadColor','enemyBodyColor'))})==1
assert not any(data[x] for x in ('changeEnemyColorOnHit','changeEnemyColorOnLookAt','setEnemyBodyColorAsAttackColor'))
assert len(k.CATALOG)==146
with tempfile.TemporaryDirectory() as temp:
    root=Path(temp)/'game';cfg=Path(temp)/'cfg';f=io.BytesIO()
    dummy={name:name.encode() for name in k.CATALOG}
    manifest={n:k.blob(v) for n,v in dummy.items()}
    with zipfile.ZipFile(f,'w') as z:
        for p,b in dummy.items():z.writestr('revision/'+p,b)
        z.writestr('revision/unsafe.bat','bad')
    assert k.checked_archive(f.getvalue(),manifest)==dummy
    try:k.checked_archive(f.getvalue(),k.CATALOG)
    except ValueError:pass
    else:raise AssertionError
    for engine in ('Keep','Performance','Input-Related','Quality'):
        for pal in ('Keep','MattyOW','Plague','Sencky'):
            plan=k.plan(root,cfg,dummy,engine,pal)
            assert len(plan)==141+(engine!='Keep')+(pal!='Keep')
    orig=cfg/'Engine.ini';k.atomic(orig,b'before')
    folder=Path(temp)/'save'
    assert k.apply(plan,folder)==143
    k.atomic(cfg/'Palette.ini',b'edited')
    assert k.undo(folder,set(plan))==1
    assert orig.read_bytes()==b'before' and (cfg/'Palette.ini').read_bytes()==b'edited'
    assert not list(root.rglob('*.json'))
    assert len(k.plan(root,cfg,{},'Keep','Keep'))==1
print('Kovaaks fixture tests OK')
track=dict(title='Bladee - Example',duration=175000)
x=dict(name='Example',artists=[dict(name='Bladee')],duration_ms=175500,uri='spotify:track:'+'a'*22)
assert t.match(track,[x])==x
assert not t.match(track,[x,dict(x,uri='spotify:track:'+'b'*22)])
assert not t.match(dict(track,title='Bladee - Example (bass boosted)'),[x])
assert not t.match(track,[dict(x,duration_ms=130000)])
assert t.profile('https://soundcloud.com/user/likes?x=y')=='https://soundcloud.com/user'
for bad in ('https://evil.com/user','https://soundcloud.com/a/b','file:///c:/'):
    try:t.profile(bad)
    except ValueError:pass
    else:raise AssertionError
with patch.object(t,'request',side_effect=[dict(kind='user',id=4),dict(collection=[track],next_href=t.SC+'/more'),dict(collection=[dict(track=track)])]):
    assert list(t.likes('https://soundcloud.com/user','auth'))==[track,track]
with patch.object(t,'request') as r:
    t.save('auth',['spotify:track:'+str(i).zfill(22) for i in range(81)])
    assert r.call_count==3 and all(c.kwargs['method']=='PUT' for c in r.call_args_list)
with patch.object(t,'request',side_effect=[dict(access_token='test'),dict(tracks=dict(items=[x]))]),patch.object(t,'spotify',return_value='mock'),patch.object(t,'likes',return_value=[track]),patch.object(t,'match',return_value=x),patch.object(t,'save') as save,patch.object(t.getpass,'getpass',return_value='mock'),patch('builtins.input',side_effect=['https://soundcloud.com/user','client','spotify','','no']):
    t.main();save.assert_not_called()
print('Transfer fixture tests OK')

# MMCSS preset contract (signed DWORD representation for the .NET registry writer).
preset = json.loads((Path(__file__).resolve().parents[1] / 'PUPPYTOOL/optimizations.json').read_text(encoding='utf-8'))
entries = [r for o in preset['items'] for r in o['regs'] if r['path'] == r'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile']
expected_mmcss = {"NetworkThrottlingIndex":10,"SystemResponsiveness":10,"MaxThreadsPerProcess":8,"MaxThreadsTotal":64,"NoLazyMode":0,"SchedulerTimerResolution":10000,"LazyModeTimeout":-1,"SchedulerPeriod":1000000,"IdleDetectionCycles":1}
assert len(entries) == len(expected_mmcss)
assert {r['name']: int(r['cute']) for r in entries} == expected_mmcss
assert all(r['hive'] == 'HKLM' and r['kind'] == 'dword' for r in entries)
assert next(o for o in preset['items'] if o['id'] == 'cpu.mmcss')['advice'] == 'test'
print('MMCSS preset contract OK')

# Existing migration/repair and installer settings must agree with the selected defaults.
tool_dir = Path(__file__).resolve().parents[1] / 'PUPPYTOOL'
baseline = json.loads((tool_dir / 'CuteOS-RepairBaseline.json').read_text(encoding='utf-8'))
mmcss = {r['name']: int(r['data']) for r in baseline['entries'] if r.get('kind') == 'registry' and r['name'] in ('SystemResponsiveness','IdleDetectionCycles')}
assert mmcss == {'SystemResponsiveness':10,'IdleDetectionCycles':1}, mmcss
shell = (tool_dir / 'PUPPYTOOL-Shell.cs').read_text(encoding='utf-8')
assert 'Group("design"' not in shell
assert 'Page(area5, "wallpaper"' in shell and 'Page(area5, "winrust"' in shell and 'Tool(area5, "tray"' in shell
assert '893dee8e-2bef-41e0-89c6-b55d0929964c 100' in (tool_dir/'CuteOS-LowLatency-Settings.cmd').read_text(encoding='utf-8')
print('Shared performance defaults and retained desktop features OK')

# Nova privacy defaults and driver override isolation.
permissions = [r for r in baseline['entries'] if r.get('permissionPolicy')]
assert len(permissions) == 47 and len({(r['path'].lower(),r['name'].lower()) for r in permissions}) == 47
assert all(r['kind']=='registry' and r['operation']=='set' for r in permissions)
nova_gpu = [o for o in preset['items'] if o['id'].startswith('gpu.nova-')]
assert len(nova_gpu)==13
assert sum(o['experiment'] for o in nova_gpu)==9
assert all(o['risk']=='advanced' and o['regs'][0]['path'].startswith('{nvidia}') for o in nova_gpu)
assert not ({r['name'] for o in nova_gpu for r in o['regs']} & {r.get('name') for r in baseline['entries']})
assert '-PermissionMigration' in (tool_dir/'Install-PUPPYTOOL.ps1').read_text()
assert 'Preserved explicit privacy denial' in (tool_dir/'CuteOS-RepairBaseline.ps1').read_text()
print('Nova privacy and graphics isolation contract OK')
