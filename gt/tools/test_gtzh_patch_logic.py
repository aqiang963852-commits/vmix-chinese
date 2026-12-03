# -*- coding: utf-8 -*-
"""离线校验 gtzh_patch.py 的指纹判定与旧版升级分支（不加载 CLR，不跑真补丁）。
目录准备在 PowerShell 里做（沙箱不让 Python 写 .exe），本脚本只读。"""
import hashlib, os, sys

TOOLS = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(TOOLS)
SCRATCH = os.path.join(REPO, '_scratch')
sys.path.insert(0, TOOLS)
import gtzh_patch as P

def sha(p):
    h = hashlib.sha256()
    with open(p,'rb') as f:
        for c in iter(lambda: f.read(1<<20), b''): h.update(c)
    return h.hexdigest().upper()

fail = []
def chk(name, cond, extra=''):
    print(('[OK] ' if cond else '[FAIL] ') + name + (' ' + str(extra) if extra else ''))
    if not cond: fail.append(name)

chk('PATCHED[exe] = 本版产物 079EF4F0', P.PATCHED[P.EXE] == '079EF4F0EB8095880BAA47206BE94D4C27317B9F4FFA4CAEA3E21DA6C0B3527A')
chk('LEGACY[exe] = v1.0 产物 38B2C125', P.LEGACY[P.EXE] == '38B2C1254FAA301FC65760507DE282D86779DB5972C25F19350F51AB44C4E618')
chk('LEGACY/PATCHED 的 dll 相同', P.LEGACY[P.DLL] == P.PATCHED[P.DLL])

orig_exe = os.path.join(REPO,'GT','GTDesigner.exe.orig')
orig_dll = os.path.join(REPO,'GT','GraphicsUI.dll.orig')
old_exe  = os.path.join(REPO,'GT','GTDesigner.exe.zhprev')
new_exe  = os.path.join(REPO,'GT','GTDesigner.exe')
new_dll  = os.path.join(REPO,'GT','GraphicsUI.dll')
chk('原件指纹 = ORIG', sha(orig_exe)==P.ORIG[P.EXE] and sha(orig_dll)==P.ORIG[P.DLL])
chk('本版产物指纹 = PATCHED', sha(new_exe)==P.PATCHED[P.EXE] and sha(new_dll)==P.PATCHED[P.DLL])
chk('zhprev 是 v1.0 产物', sha(old_exe)==P.LEGACY[P.EXE])

def state(exe, dll):
    P.PATHS[P.EXE] = exe; P.PATHS[P.DLL] = dll
    return P.detect()[0]

chk('原版 -> original', state(orig_exe, orig_dll) == 'original')
chk('本版 -> patched', state(new_exe, new_dll) == 'patched')
chk('v1.0 -> legacy', state(old_exe, new_dll) == 'legacy')
chk('v1.0 exe + 原版 dll -> unknown', state(old_exe, orig_dll) == 'unknown')

d1 = os.path.join(SCRATCH, 'legacy1')
d2 = os.path.join(SCRATCH, 'legacy2')
P.PATHS[P.EXE] = os.path.join(d1,'GTDesigner.exe')
chk('restore_source 用 .bak', P.restore_source(P.EXE) == os.path.join(d1,'GTDesigner.exe.bak'))
P.PATHS[P.EXE] = os.path.join(d2,'GTDesigner.exe')
try:
    P.restore_source(P.EXE); chk('无备份 -> Fail(3)', False)
except P.Fail as e:
    chk('无备份 -> Fail(3)', e.code == 3, e.msg)

# 临时目录清理：只删 1 小时前的 gtzh-*，新的和不相干的都不动
import tempfile, time
pr = os.path.join(SCRATCH, 'prunetest')
os.makedirs(os.path.join(pr, 'gtzh-old', 'sub'), exist_ok=True)
os.makedirs(os.path.join(pr, 'gtzh-new'), exist_ok=True)
os.makedirs(os.path.join(pr, 'other-old'), exist_ok=True)
open(os.path.join(pr, 'gtzh-old', 'sub', 'step2.exe'), 'wb').write(b'x')
two_hours = time.time() - 7200
for d in ('gtzh-old', 'other-old'):
    os.utime(os.path.join(pr, d), (two_hours, two_hours))
_old = tempfile.tempdir
tempfile.tempdir = pr
_stuck = P.prune_stale_workdirs()
tempfile.tempdir = _old
chk('清掉 1 小时前的 gtzh-*', not os.path.exists(os.path.join(pr, 'gtzh-old')))
chk('不动刚建的 gtzh-*', os.path.exists(os.path.join(pr, 'gtzh-new')))
chk('不动不相干的目录', os.path.exists(os.path.join(pr, 'other-old')))
chk('prune 返回 list（删不掉的会报给用户，不再静默吞）', isinstance(_stuck, list))
chk('能删干净时返回空列表', _stuck == [])

print('')
if fail: print('[FAIL] %d 项' % len(fail)); sys.exit(1)
print('[OK] 全部通过')
