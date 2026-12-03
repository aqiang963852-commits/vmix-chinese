# -*- coding: utf-8 -*-
"""build_zh.py -- 一条命令出成品：原版 -> 对齐魔改 -> 停靠魔改 -> 汉化。

    python tools/build_zh.py            # 写 GT/GTDesigner.exe 与 GT/GraphicsUI.dll
    python tools/build_zh.py --dry-run  # 只统计汉化会改多少条

产物 = 汉化 + 两项魔改（对齐改为「选中图层彼此对齐」、停靠改为「贴边不变形」）。
只动 GTDesigner.exe / GraphicsUI.dll，GraphicsEngine.dll 一字不改。
"""
import hashlib
import os
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
sys.path.insert(0, HERE)

import _cecil
import mod_align
import mod_dock
import patch_gt_il
import patch_gui

EXE_SRC = os.path.join(ROOT, 'GT', 'GTDesigner.exe.orig')
EXE_DST = os.path.join(ROOT, 'GT', 'GTDesigner.exe')
DLL_SRC = os.path.join(ROOT, 'GT', 'GraphicsUI.dll.orig')
DLL_DST = os.path.join(ROOT, 'GT', 'GraphicsUI.dll')


def sha256(path):
    h = hashlib.sha256()
    with open(path, 'rb') as f:
        for chunk in iter(lambda: f.read(1 << 20), b''):
            h.update(chunk)
    return h.hexdigest().upper()


def main():
    for p in (EXE_SRC, DLL_SRC):
        if not os.path.exists(p):
            raise SystemExit('缺少原始文件：' + p)

    tmp = tempfile.mkdtemp(prefix='gtzh-build-')
    step1 = os.path.join(tmp, 'step1.exe')
    step2 = os.path.join(tmp, 'step2.exe')

    mod_align.main(EXE_SRC, step1)
    mod_dock.main(step1, step2)

    patch_gt_il.SRC, patch_gt_il.DST = step2, EXE_DST
    if patch_gt_il.main() != 0:
        raise SystemExit('汉化失败')
    patch_gui.SRC, patch_gui.DST = DLL_SRC, DLL_DST
    if patch_gui.main() != 0:
        raise SystemExit('GraphicsUI.dll 汉化失败')

    for p in (EXE_DST, DLL_DST):
        print('%s  %d 字节  sha256 %s' % (os.path.basename(p), os.path.getsize(p), sha256(p)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
