# -*- coding: utf-8 -*-
"""GraphicsUI.dll 汉化（颜色/字体对话框）。

只改这两个对话框里的标签和按钮 —— 它们的 ldstr 后面跟的全是
set_Text / set_Label，不参与比较、不是 XML 键、不是控件名。

明确不碰的东西：
    '#'           颜色格式前缀，改了整个取色功能全废
    'A V S H B G R'  颜色通道标签
    'Recent' / 'item' / 'graphics'   配置文件 XML 的键
    'Blue' / 'Charcoal7'             主题名，按名字查表
    'Microsoft Sans Serif' / 'Segoe UI'  字体名

用法：
    python patch_gui.py            # 生成 GT/GraphicsUI.dll
    python patch_gui.py --dry-run
    python patch_gui.py --restore
"""
import argparse
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(HERE, 'GT', 'GraphicsUI.dll.orig')
DST = os.path.join(HERE, 'GT', 'GraphicsUI.dll')
CECIL = os.path.join(HERE, 'tools', 'lib', 'Mono.Cecil.dll')

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import _cecil  # noqa: E402  (加载 Cecil，兼治 0x80131515)

TERMS = {
    # 两个对话框共用的按钮
    'Apply': '应用', 'Cancel': '取消', 'OK': '确定',
    # 窗体标题
    'Color': '颜色', 'Font': '字体',
    # 字体对话框
    'Strikethrough': '删除线', 'Underline': '下划线',
    'Size:': '字号：', 'Font Style:': '字体样式：', 'Font:': '字体：',
    'Font Weight:': '字重：', 'Line Spacing:': '行距：',
}

# 中文回落到宋体发虚，跟着主程序一起换雅黑
FONTS = ('Segoe UI', 'Microsoft Sans Serif')
FONT_TO = '微软雅黑'


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--dry-run', action='store_true')
    ap.add_argument('--restore', action='store_true')
    a = ap.parse_args()

    if a.restore:
        import shutil
        shutil.copy2(SRC, DST)
        print('已还原 →', DST)
        return 0
    if not os.path.exists(SRC):
        print('缺少备份：', SRC)
        return 1

    import clr
    _cecil.load(clr)
    from Mono.Cecil import AssemblyDefinition

    asm = AssemblyDefinition.ReadAssembly(SRC)

    def walk(t):
        yield t
        for n in t.NestedTypes:
            yield from walk(n)

    hits = {}
    n_font = 0
    for t in asm.MainModule.Types:
        for tt in walk(t):
            for m in tt.Methods:
                if not m.HasBody:
                    continue
                for ins in m.Body.Instructions:
                    if ins.OpCode.Value != 0x72:
                        continue
                    s = ins.Operand
                    if s in FONTS:
                        n_font += 1
                        if not a.dry_run:
                            ins.Operand = FONT_TO
                        continue
                    if s in TERMS:
                        hits.setdefault(s, 0)
                        hits[s] += 1
                        if not a.dry_run:
                            ins.Operand = TERMS[s]

    print('词表 %d 条，命中 %d 条 / %d 处；字体 %d 处'
          % (len(TERMS), len(hits), sum(hits.values()), n_font))
    for k in TERMS:
        if k not in hits:
            print('   未命中:', repr(k))

    if a.dry_run:
        print('[dry-run] 未写入')
        return 0

    asm.Write(DST)
    print('已写入 →', DST)
    print('大小 %d → %d 字节' % (os.path.getsize(SRC), os.path.getsize(DST)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
