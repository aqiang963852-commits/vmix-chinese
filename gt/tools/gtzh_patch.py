# -*- coding: utf-8 -*-
"""GTZhPatch -- GT 字幕设计器（GT Designer 6.0.0.3）汉化补丁的安装器命令行入口。

用法:
    GTZhPatch.exe --check --gt "<vMix目录>\\GT" [--log <日志>]
    GTZhPatch.exe --apply --gt "<vMix目录>\\GT" [--log <日志>]
    GTZhPatch.exe --apply --exe <GTDesigner.exe> --dll <GraphicsUI.dll> [--log <日志>]

退出码: 0 成功 / 1 其它错误 / 2 需要管理员权限 / 3 版本不认识 / 4 目录或文件缺失

授权: GNU GPL-3.0（见仓库 LICENSE）。衍生分发须同样以 GPL-3.0 开源并保留作者署名。
作者: https://github.com/aqiang963852-commits/gt-designer-zh
"""
import argparse
import contextlib
import hashlib
import io
import os
import shutil
import sys
import tempfile
import time
import traceback

GT_VERSION = '6.0.0.3'
PATCH_VERSION = '1.1'
EXE = 'GTDesigner.exe'
DLL = 'GraphicsUI.dll'

# 适配版本的指纹：只认这两对，其余一律拒绝改写
ORIG = {
    EXE: 'C31F044F3F657D2D2E1621BFD83A2A7D822FD6D8943465908E9FA290F9AD8FF1',
    DLL: '5711817E0C13F888A35A0FC8B347C9AA0C374984C455002B19DFA7FDAB4AA798',
}
PATCHED = {
    EXE: '079EF4F0EB8095880BAA47206BE94D4C27317B9F4FFA4CAEA3E21DA6C0B3527A',
    DLL: '50896C1F050B858A8E9073E23FB523B3912F53A7C68292D2B4CC4F7374D8353D',
}
# v1.0 的产物（只有汉化，没有「对齐彼此对齐 / 停靠不变形」两项改进）：允许从 .bak 升级
LEGACY = {
    EXE: '38B2C1254FAA301FC65760507DE282D86779DB5972C25F19350F51AB44C4E618',
    DLL: '50896C1F050B858A8E9073E23FB523B3912F53A7C68292D2B4CC4F7374D8353D',
}
SRC = {}

BODY = []
STATE = None
PATHS = {}


class Fail(Exception):
    def __init__(self, code, msg):
        Exception.__init__(self, msg)
        self.code = code
        self.msg = msg


def _is_link(p):
    """目录 junction / 符号链接：FILE_ATTRIBUTE_REPARSE_POINT = 0x400。"""
    return bool(getattr(os.lstat(p), 'st_file_attributes', 0) & 0x400)


def _scrub(s):
    """日志常被贴进工单：把本机用户目录与临时目录换成 ~ / %TEMP%，别把用户名带出去。"""
    tmpd = tempfile.gettempdir()
    home = os.path.expanduser('~')
    for a, b in ((tmpd, '%TEMP%'), (home, '~')):
        if a and len(a) > 1:
            s = s.replace(a, b)
    return s


def say(msg=''):
    BODY.append(_scrub(str(msg)))


def prune_stale_workdirs(keep_hours=1):
    """清掉以前运行留下的临时目录。Windows 上 rmtree 删不掉刚生成的 step2.exe（CLR 还占着文件），
    finally 里的清理会静默失败 —— 每次打补丁白留约 0.9 MB。只删 1 小时前的，避开正在跑的那一份。

    返回删不掉的路径：提权运行时由管理员账户建的工作目录，普通用户连列都列不了，
    只能提示用户自己用管理员权限清 —— 不要再静默吞掉。"""
    root = tempfile.gettempdir()
    stuck = []
    try:
        names = os.listdir(root)
    except OSError:
        return stuck
    now = time.time()
    for name in names:
        if not name.startswith('gtzh-'):
            continue
        p = os.path.join(root, name)
        try:
            if _is_link(p):
                continue   # 目录 junction / 链接：不跟进去删，那本来就不是我们建的目录
            if os.path.isdir(p) and now - os.path.getmtime(p) > keep_hours * 3600:
                shutil.rmtree(p, ignore_errors=True)
                if os.path.exists(p):
                    stuck.append(p)
        except OSError:
            stuck.append(p)
    return stuck


def sha256(path):
    h = hashlib.sha256()
    with open(path, 'rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            h.update(chunk)
    return h.hexdigest().upper()


def lib_dir():
    base = getattr(sys, '_MEIPASS', None) or os.path.dirname(os.path.abspath(__file__))
    for cand in (os.path.join(base, 'lib'), os.path.join(os.path.dirname(os.path.abspath(__file__)), 'lib')):
        if os.path.isdir(cand):
            return cand
    return os.path.join(base, 'lib')


def detect():
    got = {EXE: sha256(PATHS[EXE]), DLL: sha256(PATHS[DLL])}
    if got == PATCHED:
        return 'patched', got
    if got == ORIG:
        return 'original', got
    # 上次运行死在两次 install_file 之间：可能一个文件已是产物、另一个还是原版。
    # 这仍然是可以继续装的状态，否则会永久 exit 3，用户只能手工用 .bak 还原。
    if all(got[n] in (ORIG[n], PATCHED[n]) for n in (EXE, DLL)):
        return 'original', got
    if got == LEGACY:
        return 'legacy', got
    return 'unknown', got


def restore_source(name):
    """旧版补丁 -> 用安装器留下的 .bak 当原料重新生成。"""
    for cand in (name + '.bak', name + '.orig'):
        p = os.path.join(os.path.dirname(PATHS[name]), cand)
        if os.path.isfile(p) and sha256(p) == ORIG[name]:
            return p
    raise Fail(3, '检测到旧版补丁（v1.0，没有对齐/停靠改进），但找不到原版备份 %s.bak。'
                  '请先还原原版，或用 --exe/--dll 指定原版文件。' % name)


def writable(path):
    """能写返回 None，不能写返回给用户看的原因（占用和没权限要分开说）。"""
    try:
        with open(path, 'ab'):
            pass
        return None
    except PermissionError as e:
        # WinError 32 = ERROR_SHARING_VIOLATION：杀软/索引器/GT 自己占着句柄，
        # 这时候提示「请以管理员身份运行」只会让人白折腾
        if getattr(e, 'winerror', None) == 32:
            return '文件正被占用，请关掉 GT 与杀软实时扫描后重试：%s' % path
        return '没有写权限，请以管理员身份运行：%s' % path


def copy_atomic(src, dst):
    """copy2 到同目录 tmp，fsync 落盘后 os.replace —— 断电/占用都不会留下半截目标。

    直接 copy2 覆盖 Program Files 里的 exe/dll，断电或文件被占用会留半截文件，
    而指纹白名单随后拒绝再动，用户只能重装 vMix。
    """
    tmp = '%s.tmp-%s' % (dst, os.urandom(3).hex())
    try:
        shutil.copy2(src, tmp)
        with open(tmp, 'r+b') as f:   # 目录项替换是原子的，但数据块可能还在缓存里
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, dst)
    except BaseException:
        if os.path.exists(tmp):
            try:
                os.remove(tmp)
            except OSError:
                pass
        raise


def install_file(src, dst):
    """把 src 装到 dst：先留英文原版备份，再原子替换。

    .bak 只在 dst 确实是英文原版时才建/重建：dst 已是汉化产物时别把产物存成备份，
    .bak 是半截的（上次被打断）也要重建，否则那份坏备份会被永远复用。
    """
    orig = ORIG.get(os.path.basename(dst))
    bak = dst + '.bak'
    if orig and sha256(dst) == orig:
        if not (os.path.isfile(bak) and sha256(bak) == orig):
            copy_atomic(dst, bak)
    copy_atomic(src, dst)


def patch_pair(workdir):
    # 本 exe 用 Python 3.8 + pythonnet 3.0.5 打包，跑在系统自带的 .NET Framework 4.8 上
    # （和 vMix 本体同一个运行时，用户无需另装 .NET）。pythonnet 3.1+ 砍掉了 Framework 通道，
    # 3.2 在 Python 3.13 上只能走 coreclr，所以这里锁死 3.8/3.0.5 这条线，别再升级。
    # 显式锁 netfx：clr_loader 在「看到 DOTNET_ROOT」时会自作主张改走 coreclr，
    # 那台机器若又没装 .NET 6+ 就会失败。锁死 netfx = 只用系统自带的 Framework 4.8。
    # 万一某台机器没有 Framework（Windows 8 以下才会），用户可设 PYTHONNET_RUNTIME=coreclr。
    os.environ.setdefault('PYTHONNET_RUNTIME', 'netfx')
    import _cecil
    import mod_align as A
    import mod_dock as D
    import patch_gt_il as P
    import patch_gui as G

    cecil = os.path.join(lib_dir(), 'Mono.Cecil.dll')
    _cecil.CECIL = cecil
    A.CECIL = cecil
    D.CECIL = cecil
    P.CECIL = cecil
    G.CECIL = cecil

    src_exe = os.path.join(workdir, EXE + '.orig')
    src_dll = os.path.join(workdir, DLL + '.orig')
    shutil.copy2(SRC.get(EXE, PATHS[EXE]), src_exe)
    shutil.copy2(SRC.get(DLL, PATHS[DLL]), src_dll)
    step1 = os.path.join(workdir, 'step1.exe')
    step2 = os.path.join(workdir, 'step2.exe')
    P.SRC, P.DST = step2, os.path.join(workdir, EXE)
    G.SRC, G.DST = src_dll, os.path.join(workdir, DLL)

    saved = sys.argv
    buf = io.StringIO()
    try:
        with contextlib.redirect_stdout(buf):
            # 顺序固定：两项魔改（对齐彼此对齐 / 停靠不变形）先落，再汉化
            sys.argv = ['mod_align.py']
            A.main(src_exe, step1)
            sys.argv = ['mod_dock.py']
            D.main(step1, step2)
            sys.argv = ['patch_gt_il.py']
            rc1 = P.main()
            sys.argv = ['patch_gui.py']
            rc2 = G.main()
    finally:
        sys.argv = saved
    for line in buf.getvalue().splitlines():
        say('  ' + line)
    if rc1 != 0 or rc2 != 0:
        raise Fail(1, '补丁脚本返回 %s / %s' % (rc1, rc2))
    return P.DST, G.DST


def resolve(a):
    gt = os.path.abspath(a.gt) if a.gt else None
    if gt and not os.path.isdir(gt):
        raise Fail(4, '找不到 GT 目录：%s' % gt)
    if not gt and not (a.exe and a.dll):
        raise Fail(4, '需要 --gt，或同时给 --exe 与 --dll')
    PATHS[EXE] = os.path.abspath(a.exe) if a.exe else os.path.join(gt, EXE)
    PATHS[DLL] = os.path.abspath(a.dll) if a.dll else os.path.join(gt, DLL)
    for name in (EXE, DLL):
        if not os.path.isfile(PATHS[name]):
            raise Fail(4, '缺少文件：%s' % PATHS[name])


def run(a):
    global STATE
    resolve(a)
    say('GT 字幕设计器汉化补丁 %s（适配 GT %s）' % (PATCH_VERSION, GT_VERSION))
    say('目标目录：%s' % os.path.basename(os.path.dirname(PATHS[EXE])))
    STATE, got = detect()
    say('%s = %s' % (EXE, got[EXE]))
    say('%s = %s' % (DLL, got[DLL]))

    if STATE == 'unknown':
        say('')
        say('这两个文件的指纹既不是 GT %s 的原版，也不是本补丁的产物。' % GT_VERSION)
        say('GT 可能升级过，或装的是别的版本 —— 为免改坏，一个字节都不写。')
        raise Fail(3, '版本不认识（不是 GT %s 的原版或已汉化版）' % GT_VERSION)

    if a.check:
        say('结论：%s' % {'patched': '已打过本版补丁',
                         'legacy': '装的是旧版补丁 v1.0（缺对齐/停靠改进），可以升级',
                         'original': '未打补丁的原版'}[STATE])
        return

    if STATE == 'patched':
        say('已经是打过本版补丁的文件，跳过改写。')
        return

    if STATE == 'legacy':
        for name in (EXE, DLL):
            SRC[name] = restore_source(name)
        say('检测到旧版补丁 v1.0，改用原版备份重新生成（含对齐/停靠改进）。')

    for name in (EXE, DLL):
        why = writable(PATHS[name])
        if why:
            raise Fail(2, why)

    say('')
    say('开始生成补丁（在临时目录进行，成功后才覆盖原文件）…')
    workdir = tempfile.mkdtemp(prefix='gtzh-')
    try:
        try:
            out_exe, out_dll = patch_pair(workdir)
        except RuntimeError as e:
            raise Fail(1, 'CLR 加载失败：%s（常见原因：程序或临时目录在 OneDrive/网络位置、或临时目录不可写；'
                          '把 GTZhPatch.exe 复制到本地磁盘目录如 C:\\Temp 后重试；'
                          '若提示 Loader.Initialize，说明缺 .NET 运行时：装 .NET 8 Desktop Runtime 后重试）' % e)
        made = {EXE: sha256(out_exe), DLL: sha256(out_dll)}
        if made != PATCHED:
            raise Fail(1, '补丁产物与预期不一致，未写入：%s / %s' % (made[EXE], made[DLL]))
        install_file(out_exe, PATHS[EXE])
        install_file(out_dll, PATHS[DLL])
    finally:
        shutil.rmtree(workdir, ignore_errors=True)
        if os.path.exists(workdir):
            say('提示：临时目录没删干净（%s）。它可能属于提权运行时用的管理员账户，'
                '请用管理员权限删除，或直接用安装器（安装器会在提权进程里收尾）。' % workdir)

    if {EXE: sha256(PATHS[EXE]), DLL: sha256(PATHS[DLL])} != PATCHED:
        raise Fail(1, '写入后校验不一致')
    say('已写入补丁。')
    STATE = 'patched'


def write_log(path, text):
    """--log 常指向用户可写的 %TEMP%：不跟随符号链接/junction，写同目录 tmp 再 replace。

    否则同用户的低权限进程预放一个链接，就能借提权运行的我们把任意文件截断。
    """
    if os.path.islink(path):
        return False
    tmp = '%s.tmp-%s' % (path, os.urandom(3).hex())
    try:
        with open(tmp, 'w', encoding='utf-8', newline='\n') as f:
            f.write(text)
        os.replace(tmp, path)
        return True
    except OSError:
        if os.path.exists(tmp):
            try:
                os.remove(tmp)
            except OSError:
                pass
        return False


def finish(a, code, result, tail):
    text = '\n'.join(BODY + ['##RESULT ' + result] + tail) + '\n'
    if a.log:
        if write_log(a.log, text):
            return code
    try:
        sys.stdout.write(text)
        sys.stdout.flush()
    except Exception:
        pass
    return code


def main():
    if sys.stdout is not None:
        try:
            sys.stdout.reconfigure(encoding='utf-8')
        except Exception:
            pass

    ap = argparse.ArgumentParser(prog='GTZhPatch',
                                 description='GT 字幕设计器汉化补丁（适配 GT %s）' % GT_VERSION,
                                 epilog='GPL-3.0 · 作者 https://github.com/aqiang963852-commits/gt-designer-zh')
    ap.add_argument('--check', action='store_true', help='只检测，不写任何文件')
    ap.add_argument('--apply', action='store_true', help='就地改写 GTDesigner.exe 与 GraphicsUI.dll')
    ap.add_argument('--gt', help='vMix 的 GT 目录（含 GTDesigner.exe 与 GraphicsUI.dll）')
    ap.add_argument('--exe', help='直接指定 GTDesigner.exe（与 --dll 配合）')
    ap.add_argument('--dll', help='直接指定 GraphicsUI.dll')
    ap.add_argument('--log', help='日志文件（UTF-8）；不给则写 stdout')
    a = ap.parse_args()

    if a.check == a.apply:
        say('需要且只能指定一个：--check 或 --apply')
        return finish(a, 1, 'fail: 参数错误，需要 --check 或 --apply', [])

    code, result = 1, 'fail: 未知错误'
    try:
        # --check 一个字节都不写，也不许删（接口文档就是这么写的）
        stuck = prune_stale_workdirs() if a.apply else []
        if stuck:
            say('提示：有 %d 个旧的临时目录删不掉（权限不足），可用管理员身份删除：%s'
                % (len(stuck), stuck[0]))
        run(a)
        code, result = 0, 'ok'
    except Fail as e:
        code, result = e.code, 'fail: ' + e.msg
    except Exception as e:
        for line in traceback.format_exc().splitlines():
            say('  ' + line)
        code, result = 1, 'fail: 意外错误：%s' % e

    tail = []
    if STATE:
        tail.append('##STATE ' + STATE)
    if code == 0 and a.apply:
        for name in (EXE, DLL):
            tail.append('##SHA256 %s=%s' % (name, sha256(PATHS[name])))
    return finish(a, code, result, tail)


if __name__ == '__main__':
    sys.exit(main())
