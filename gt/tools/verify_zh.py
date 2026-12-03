# -*- coding: utf-8 -*-
"""
verify_zh.py —— 汉化产物自检（改完必跑）
=========================================
拿产物 GT/GTDesigner.exe 和原件 GT/GTDesigner.exe.orig 逐条对比 ldstr：

  1. 身份串（GetProperty 的键、set_Name 的控件名、CompareString 的比较对象、
     CallByName 的方法名、My.Settings 的键）必须**一字未改** —— 改了就功能失效。
  2. 显示串（set_Text / set_Label / set_ToolTip / set_Filter …）应当已翻成中文，
     剩下的英文会列出来，作为下一轮补词的依据。
  3. 探针：几个关键中文串必须在，几个关键英文串必须原样。

用法：
    python verify_zh.py            # 通过返回 0，失败返回 1
"""
import importlib.util
import os
import re
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TOOLS = os.path.join(HERE, 'tools')
SRC = os.path.join(HERE, 'GT', 'GTDesigner.exe.orig')
DST = os.path.join(HERE, 'GT', 'GTDesigner.exe')

# 判定表直接借 patch_gt_il.py 的，避免两份名单走散
spec = importlib.util.spec_from_file_location('pgi', os.path.join(TOOLS, 'patch_gt_il.py'))
P = importlib.util.module_from_spec(spec)
spec.loader.exec_module(P)

import clr
P._cecil.load(clr)
from Mono.Cecil import AssemblyDefinition
from Mono.Cecil.Cil import OpCodes


def sink_of(body, i):
    if i + 1 >= len(body):
        return None
    nxt = body[i + 1]
    if nxt.OpCode in (OpCodes.Call, OpCodes.Callvirt, OpCodes.Newobj) and nxt.Operand is not None:
        dt = getattr(nxt.Operand, 'DeclaringType', None)
        name = getattr(nxt.Operand, 'Name', '')
        return '%s::%s' % (str(dt).split('.')[-1], name) if dt is not None else name
    return None


def looks_like_lookup(body, i):
    for j in range(i + 1, min(len(body), i + 4)):
        ins = body[j]
        if ins.OpCode in (OpCodes.Call, OpCodes.Callvirt) and ins.Operand is not None:
            return getattr(ins.Operand, 'Name', '') in P.COMPARE_METHODS
    return False


def walk(t):
    yield t
    for n in t.NestedTypes:
        for x in walk(n):
            yield x


def tip_texts():
    """我们自己注入的中文提示集合（构造器静态提示 + 字体按钮提示）。"""
    out = set()
    for tbl in P.CTOR_TIPS.values():
        out.update(tbl.values())
    out.update(P.FONT_TIPS.values())
    return out


def injected_ldstr(body, i, tips):
    """这条 ldstr 是不是补丁插进去的（不是原件里的字符串）。"""
    if i + 1 >= len(body):
        return False
    nxt = body[i + 1]
    name = getattr(nxt.Operand, 'Name', '')
    if name == P.HELPER_NAME and i >= 1 and body[i - 1].OpCode.Name == 'dup':
        return True                      # 菜单/画廊项提示块：dup; ldstr; call ZhHint
    if (name == 'set_ToolTip' and body[i].Operand in tips and i >= 2
            and body[i - 2].OpCode.Name == 'ldarg.0'
            and body[i - 1].OpCode.Name == 'callvirt'
            and getattr(body[i - 1].Operand, 'Name', '') in ctor_getters()):
        return True                      # 构造器/字体静态提示块
    return False


def ctor_getters():
    out = set()
    for tbl in P.CTOR_TIPS.values():
        for f in tbl:
            out.add('get_' + f[1:])
    out.update('get_' + f for f in P.FONT_TIPS)
    return out


def scan(mod):
    """{方法全名: [(ldstr 原文, 落点, 是否像查表)]}，按指令顺序；另返回方法表。"""
    rows, meths = {}, {}
    types = []
    for top in mod.Types:
        types.extend(walk(top))
    for t in types:
        for m in t.Methods:
            if not m.HasBody:
                continue
            meths[m.FullName] = m
            body = list(m.Body.Instructions)
            out = []
            tips = tip_texts()
            for i, ins in enumerate(body):
                if ins.OpCode.Value != 0x72 or not isinstance(ins.Operand, str):
                    continue
                if injected_ldstr(body, i, tips):
                    continue
                out.append((ins.Operand, sink_of(body, i), looks_like_lookup(body, i)))
            if out:
                rows[m.FullName] = out
    return rows, meths


def is_ascii(s):
    return all(ord(c) < 128 for c in s)


NONE_SITES = ('MaskItemClick', 'BoundingItemClick', 'ClearObjectMenu')


def kind_of(s, sink, lookup, mname=''):
    if s == 'None' and mname.split('::')[-1].split('(')[0] in NONE_SITES:
        return 'self-consistent'      # 菜单项文字与 CompareString 一起翻
    if s in P.SELF_CONSISTENT:
        return 'self-consistent'      # 显示与比较两侧同翻，行为不变
    if sink in P.IDENTITY_SINKS or lookup:
        return 'identity'
    if sink in P.DISPLAY_SINKS:
        return 'display'
    if s in P.NEVER:
        return 'identity'
    return 'loose'                    # 字段赋值、拼接参数等无落点的显示串


def main():
    try:
        sys.stdout.reconfigure(encoding='utf-8')
    except Exception:
        pass
    if not os.path.exists(DST):
        print('没有产物：', DST)
        return 1
    old, _ = scan(AssemblyDefinition.ReadAssembly(SRC).MainModule)
    new, meths = scan(AssemblyDefinition.ReadAssembly(DST).MainModule)

    changed, fonts, injected = [], 0, 0
    problems, gaps = [], {}
    for name, rows in old.items():
        nrows = new.get(name) or []
        if len(nrows) < len(rows):
            problems.append('方法 %s 的 ldstr 少了（%d → %d）' % (name, len(rows), len(nrows)))
            continue
        # 补丁只往方法末尾追加指令（工具按钮的 set_Text/set_ToolTipText），
        # 所以前段按序号一一对应。
        injected += len(nrows) - len(rows)
        for (os_, osink, olook), (ns, _, _) in zip(rows, nrows):
            if os_ == ns:
                if osink in P.DISPLAY_SINKS and is_ascii(os_) and len(os_) > 1:
                    gaps.setdefault(os_, osink)
                continue
            if os_ in P.FONTS and ns == P.FONT_TO:
                fonts += 1
                continue
            k = kind_of(os_, osink, olook, name)
            if k == 'identity':
                problems.append('身份串被改了：%r → %r（%s @ %s）'
                                % (os_, ns, osink or '比较/查表', name))
            elif not is_ascii(ns):
                changed.append((k, os_, ns, osink))

    # ── 探针 ──
    all_new = set()
    for rows in new.values():
        all_new.update(r[0] for r in rows)
    must_zh = ['文件', '主页', '样式', '格式', '效果', '动画', '数据', '撤销',
               '复制', '粘贴', '尺寸模式', '位置', '旋转', '尺寸', '对象', '实线', '文本']
    must_en = ['Anchor', 'Text', 'Theme', 'Object', 'Reveal', 'None',
               'Rounded', 'Square', '.gtxml', '.gtzip', 'Feather']
    for s in must_zh:
        if s not in all_new:
            problems.append('缺少中文探针：%r' % s)
    for s in must_en:
        if s not in all_new:
            problems.append('英文身份串不见了：%r' % s)

    # ── 左侧工具栏：取类型名必须走 ToolTipText ──
    tool = [m for n, m in meths.items() if '::toolRectangle_Click' in n]
    if not tool:
        problems.append('找不到 toolRectangle_Click')
    else:
        ops = [str(i.Operand) for i in tool[0].Body.Instructions
               if i.OpCode in (OpCodes.Call, OpCodes.Callvirt) and i.Operand is not None]
        if not any(o.endswith('get_ToolTipText()') for o in ops):
            problems.append('toolRectangle_Click 没有改用 get_ToolTipText（会拿中文当类型名）')
        if any(o.endswith('ToolStripItem::get_Text()') for o in ops):
            problems.append('toolRectangle_Click 还在用 get_Text')

    print('逐条对比 %d 个方法、%d 条 ldstr（产物 %d 条，末尾追加 %d 条）'
          % (len(old), sum(len(v) for v in old.values()),
             sum(len(v) for v in new.values()), injected))
    print('已翻 %d 处，字体 %d 处' % (len(changed) + fonts, fonts))
    by_kind = {}
    for k, _, _, _ in changed:
        by_kind[k] = by_kind.get(k, 0) + 1
    for k in sorted(by_kind):
        print('    %-16s %d' % (k, by_kind[k]))
    if gaps:
        print('显示串仍是英文 %d 条（可补词表）：' % len(gaps))
        noise = re.compile(r'^([A-Za-z]+[0-9]+|[\d.,:%\- ]*)$')
        for s in sorted(gaps):
            if noise.match(s):
                continue
            print('    %-40r <- %s' % (s, gaps[s]))

    if problems:
        print('\n[FAIL] 自检失败 %d 项：' % len(problems))
        for p in problems:
            print('   ', p)
        return 1
    print('\n[OK] 自检通过：身份串一字未改，探针齐全')
    return 0


if __name__ == '__main__':
    sys.exit(main())
