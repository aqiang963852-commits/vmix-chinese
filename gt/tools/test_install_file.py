# -*- coding: utf-8 -*-
"""离线校验 gtzh_patch.py 的写文件路径：.bak 备份规则、原子替换、失败不留 tmp。

不加载 CLR —— patch_pair 用仓库里的 v1.1 产物冒充，只验 install_file 和 run() 的校验/退出。
用法: python test_install_file.py
"""
import argparse
import glob
import os
import shutil
import sys
import tempfile

TOOLS = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, TOOLS)
import gtzh_patch as P

REPO = os.path.dirname(TOOLS)
GT = os.path.join(REPO, 'GT')
NEW = {P.EXE: os.path.join(GT, 'GTDesigner.exe'), P.DLL: os.path.join(GT, 'GraphicsUI.dll')}
OLD = {P.EXE: os.path.join(GT, 'GTDesigner.exe.orig'), P.DLL: os.path.join(GT, 'GraphicsUI.dll.orig')}

fail = []


def chk(name, cond, extra=''):
    print(('[OK] ' if cond else '[FAIL] ') + name + (' ' + str(extra) if extra else ''))
    if not cond:
        fail.append(name)


def tmpdir(tag):
    d = tempfile.mkdtemp(prefix='gtzh-t-' + tag + '-')
    tempfile.tempdir = os.path.dirname(d)
    return d


def fresh(tag, src=None):
    d = tmpdir(tag)
    for name in (P.EXE, P.DLL):
        shutil.copy2((src or OLD)[name], os.path.join(d, name))
    return d


def tmps(d):
    return glob.glob(os.path.join(d, '*.tmp-*'))


# 1. 首次安装：生成 .bak（英文原版）+ 原子替换，目录里不留 tmp
d = fresh('install')
P.install_file(NEW[P.EXE], os.path.join(d, P.EXE))
chk('装完指纹 = PATCHED', P.sha256(os.path.join(d, P.EXE)) == P.PATCHED[P.EXE])
chk('生成 .bak 且内容 = 英文原版', P.sha256(os.path.join(d, P.EXE + '.bak')) == P.ORIG[P.EXE])
chk('不留 tmp 文件', tmps(d) == [], tmps(d))

# 2. 再来一次：.bak 已存在就不再生成任何备份（不许堆时间戳备份）
before = sorted(os.listdir(d))
bak_mtime = os.path.getmtime(os.path.join(d, P.EXE + '.bak'))
P.install_file(NEW[P.EXE], os.path.join(d, P.EXE))
chk('第二次不新增任何备份文件', sorted(os.listdir(d)) == before, sorted(os.listdir(d)))
chk('.bak 没被覆盖', os.path.getmtime(os.path.join(d, P.EXE + '.bak')) == bak_mtime)
chk('第二次后仍不留 tmp', tmps(d) == [])

# 3. 替换失败：异常抛出、tmp 删掉、目标一个字节没动
d = fresh('fail')
real_replace = os.replace


def boom(a, b):
    raise OSError('simulated replace failure')


os.replace = boom
try:
    P.install_file(NEW[P.EXE], os.path.join(d, P.EXE))
    chk('replace 失败会抛出', False)
except OSError:
    chk('replace 失败会抛出', True)
finally:
    os.replace = real_replace
chk('失败后目标仍是英文原版', P.sha256(os.path.join(d, P.EXE)) == P.ORIG[P.EXE])
chk('失败后不留 tmp', tmps(d) == [], tmps(d))

# 4. run() 端到端：原版 -> 装成 v1.1；再跑一次识别为已汉化、不重复打补丁
args = argparse.Namespace(check=False, apply=True, gt=None, exe=None, dll=None, log=None)


def fake_pair(workdir):
    out = []
    for name in (P.EXE, P.DLL):
        p = os.path.join(workdir, 'out-' + name)
        shutil.copy2(NEW[name], p)
        out.append(p)
    return out[0], out[1]


P.patch_pair = fake_pair
d = fresh('run')
args.gt = d
P.run(args)
chk('run() 后 = PATCHED', P.sha256(os.path.join(d, P.EXE)) == P.PATCHED[P.EXE]
    and P.sha256(os.path.join(d, P.DLL)) == P.PATCHED[P.DLL])
chk('run() 后 STATE=patched', P.STATE == 'patched')
chk('run() 后留 .bak', P.sha256(os.path.join(d, P.EXE + '.bak')) == P.ORIG[P.EXE])
chk('run() 后不留 tmp', tmps(d) == [])
snap = sorted(os.listdir(d))
P.run(args)
chk('二次 run() 跳过、不新增文件', sorted(os.listdir(d)) == snap, sorted(os.listdir(d)))

# 4b. 上次死在两次 install_file 之间（exe 已换、dll 还是原版）：仍要能继续装，不许 exit 3 锁死
d = fresh('half')
shutil.copy2(NEW[P.EXE], os.path.join(d, P.EXE))
P.PATHS[P.EXE] = os.path.join(d, P.EXE)
P.PATHS[P.DLL] = os.path.join(d, P.DLL)
chk('半装状态 -> original', P.detect()[0] == 'original')
args.gt = d
P.STATE = None
P.run(args)
chk('半装后能装完', P.sha256(os.path.join(d, P.EXE)) == P.PATCHED[P.EXE]
    and P.sha256(os.path.join(d, P.DLL)) == P.PATCHED[P.DLL])

# 4c. .bak 是半截的（上次被打断）：要重建成英文原版，不许复用
d = fresh('badbak')
with open(os.path.join(d, P.EXE + '.bak'), 'wb') as f:
    f.write(b'half')
P.install_file(NEW[P.EXE], os.path.join(d, P.EXE))
chk('半截 .bak 被重建成英文原版', P.sha256(os.path.join(d, P.EXE + '.bak')) == P.ORIG[P.EXE])

# 4d. 目标本来已是产物：别把产物存成 .bak
d = fresh('nobak')
shutil.copy2(NEW[P.EXE], os.path.join(d, P.EXE))
P.install_file(NEW[P.EXE], os.path.join(d, P.EXE))
chk('目标是产物时不产生 .bak', not os.path.exists(os.path.join(d, P.EXE + '.bak')))

# 5. 写完再校验：产物不对 -> Fail(1)，一个字节都不写
def bad_pair(workdir):
    out = []
    for name in (P.EXE, P.DLL):
        p = os.path.join(workdir, 'out-' + name)
        shutil.copy2(OLD[name], p)
        out.append(p)
    return out[0], out[1]


P.patch_pair = bad_pair
d = fresh('badpair')
args.gt = d
P.STATE = None
try:
    P.run(args)
    chk('产物不对 -> Fail(1)', False)
except P.Fail as e:
    chk('产物不对 -> Fail(1)', e.code == 1, e.msg)
chk('产物不对时目标未改', P.sha256(os.path.join(d, P.EXE)) == P.ORIG[P.EXE])
chk('产物不对时没有 .bak、没有 tmp',
    not os.path.exists(os.path.join(d, P.EXE + '.bak')) and tmps(d) == [])

print('')
if fail:
    print('[FAIL] %d 项' % len(fail))
    sys.exit(1)
print('[OK] 全部通过')
