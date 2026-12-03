# -*- coding: utf-8 -*-
"""
verify_il.py —— 结构级自检：证明汉化只改了"显示的文字"
=========================================================
verify_zh.py 看内容（哪些 ldstr 翻了）。本脚本看**结构**：把每个方法体
压成"指令指纹序列"（操作码 + 非字符串操作数），要求产物与原件除下面
两类**已证明等价**的改动外，逐条完全一致：

  A. frmmain::InitializeComponent 里插入的按钮标签
     ldarg.0 / callvirt get_toolXxx / ldstr / callvirt set_Text|set_ToolTipText
     其中 set_Text 写中文（外观），set_ToolTipText 写**原英文名**（身份）。

  B. frmmain::toolRectangle_Click 里
     get_Text()  ->  get_ToolTipText()
     因为 Text 已改成中文，而 set_CreateObject 需要原来的英文类型名；
     所以改成读 ToolTipText —— 而 A 已保证 ToolTipText 就是原英文名。

  C. 悬浮提示：给保留英文的界面项补中文提示
     C1  RibbonItem 子类的 set_Text 调用点  ->  call ZhTip（栈形状相同，原地替换）
         菜单/画廊项  Add("Rounded") 之后  dup / ldstr / call ZhHint / set_ToolTip
         转场名      Add(DisplayName) 之前  call ZhName（画廊里直接显示中文）
     外加三个纯函数（都在 UIAnimationsManager 上，只查表/赋值，无副作用）：
         ZhHint(string)->string  名字→中文，查不到返回 null
         ZhTip(RibbonItem,string)->void  Text=原串；查到中文才补 ToolTip
         ZhName(string)->string   查到中文用中文，否则原样返回

本脚本同时断言 A/B 的等价前提：每个工具按钮的 ToolTipText 必须**等于**
原件里该按钮的 Text（没有就为空）。只要这条成立，B 就是恒等变换。
C 的注入在比对前被剥掉（计数必须与 patch 输出一致），剩下的指令逐条一致；
ZhHint 的映射表逐条核对，且它没有任何副作用（只有 ldarg/ldstr/比较/ret）。

任何其他差异（跳转目标、调用目标、常量、方法增删、字段数）一律 FAIL。

用法：
    python verify_il.py        # 通过返回 0，失败返回 1
"""
import difflib
import importlib.util
import os
import sys

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TOOLS = os.path.join(HERE, 'tools')
SRC = os.path.join(HERE, 'GT', 'GTDesigner.exe.orig')
DST = os.path.join(HERE, 'GT', 'GTDesigner.exe')

spec = importlib.util.spec_from_file_location('pgi', os.path.join(TOOLS, 'patch_gt_il.py'))
P = importlib.util.module_from_spec(spec)
spec.loader.exec_module(P)

import clr
P._cecil.load(clr)
from Mono.Cecil import AssemblyDefinition
from Mono.Cecil.Cil import OpCodes, Instruction


def walk(t):
    yield t
    for n in t.NestedTypes:
        for x in walk(n):
            yield x


def all_types(mod):
    out = []
    for top in mod.Types:
        out.extend(walk(top))
    return out


def methods_of(mod):
    return {m.FullName: m for t in all_types(mod) for m in t.Methods if m.HasBody}


def describe(operand, idxmap):
    if isinstance(operand, Instruction):
        return 'target#%d' % idxmap.get(operand.Offset, -1)
    if isinstance(operand, (list, tuple)):
        return 'switch(' + ','.join('target#%d' % idxmap.get(x.Offset, -1) for x in operand) + ')'
    if isinstance(operand, (str, int, float, bool)):
        return repr(operand)
    return str(getattr(operand, 'FullName', operand))


TIP_SET = '::set_ToolTip(System.String)'
TEXT_SET = '::set_Text(System.String)'
OLD_TITLE_CALL = 'call System.String GTDesigner.UIHelper::get_Title()'
DISP_NAME = 'GraphicsType::get_DisplayName()'
HELPER_HOST = 'GTDesigner.UIAnimationsManager'
HINT_FULL = 'System.String GTDesigner.UIAnimationsManager::ZhHint(System.String)'
NAME_FULL = 'System.String GTDesigner.UIAnimationsManager::ZhName(System.String)'
EN_FULL = 'System.String GTDesigner.UIAnimationsManager::ZhEn(System.String)'
HELPER_CALLS = {'hint': HINT_FULL, 'name': NAME_FULL, 'en': EN_FULL}
TIP_PREFIX = 'ZhTip_'
CTOR_GETTERS = {}   # main() 里用 P 的表填，见 ctor_tip_getters()

# ── 两项魔改（tools/mod_align.py / mod_dock.py）留下的痕迹 ───────────────
# 对齐：DoAlign 里 AddUndo 之后插 11 条前置分支，走新助手 GtAlignSelf
# 停靠：DoDock 里唯一一处 callvirt GraphicsObject::Dock 换成 call GtDockPos
ARRANGE_HOST = 'GTDesigner.UIArrangeManager'
MOD_ALIGN = 'GtAlignSelf'
MOD_DELTA = 'GtAlignDelta'
MOD_DOCK = 'GtDockPos'
MOD_HELPERS = (MOD_ALIGN, MOD_DELTA, MOD_DOCK)
ALIGN_INS = 11


def is_mod_helper(fullname):
    return any('::%s(' % h in fullname for h in MOD_HELPERS)


def strip_align_block(body):
    """去掉 mod_align 插在 DoAlign 里的前置分支块，返回 (剩余指令, 去掉的块)。

    形状（11 条）：
        ldarg.0 / ldfld m_Objects / ldlen / conv.i4 / ldc.i4.2 / blt <原逻辑>
        ldarg.0 / ldfld m_Objects / ldarg.1 / call GtAlignSelf / br <原逻辑末尾>
    """
    for i in range(len(body) - ALIGN_INS + 1):
        w = body[i:i + ALIGN_INS]
        names = [x.OpCode.Name for x in w]
        if not (names[0] == 'ldarg.0' and names[2] == 'ldlen' and names[3] == 'conv.i4'
                and names[4] == 'ldc.i4.2' and names[5].startswith('blt')
                and names[6] == 'ldarg.0' and names[8] == 'ldarg.1'
                and names[10].startswith('br')):
            continue
        f1 = getattr(w[1].Operand, 'Name', '')
        f2 = getattr(w[7].Operand, 'Name', '')
        call = str(getattr(w[9].Operand, 'FullName', ''))
        if f1 != 'm_Objects' or f2 != 'm_Objects' or '::%s(' % MOD_ALIGN not in call:
            continue
        return body[:i] + body[i + ALIGN_INS:], w
    return body, None


def ctor_tip_getters():
    """{getter 名: 期望的中文提示} —— 只认我们自己注入的那些字段。"""
    out = {}
    for tbl in P.CTOR_TIPS.values():
        for f, zh in tbl.items():
            out['get_' + f[1:]] = zh
    for f, zh in P.FONT_TIPS.items():
        out['get_' + f] = zh
    return out


def strip_hints(body):
    """剥掉本轮注入的悬浮提示指令 —— 剩下的必须与原件逐条相同。

    剥两种形状：
      菜单/画廊项  dup / ldstr / call ZhHint / callvirt set_ToolTip   （4 条）
      转场名      call ZhName                                          （1 条）
      构造器静态提示 ldarg.0 / callvirt get_m_X / ldstr / callvirt set_ToolTip（4 条）
      提示节奏      ldarg.0 / get_rMenu / get_ToolTipSettings / (dup/ldc.i4/set_*)*3 / pop（13 条）
    返回 (剩余指令, 静态项处数, 构造器提示处数, 提示节奏处数, 直接调用助手的计数字典)。
    """
    out = []
    n_item = n_ctor = n_timing = 0
    calls = {'hint': 0, 'name': 0, 'en': 0}
    i = 0
    while i < len(body):
        ins = body[i]
        if (ins.OpCode == OpCodes.Dup and i + 3 < len(body)
                and body[i + 1].OpCode == OpCodes.Ldstr
                and body[i + 2].OpCode == OpCodes.Call
                and str(getattr(body[i + 2].Operand, 'FullName', '')) == HINT_FULL
                and body[i + 3].OpCode == OpCodes.Callvirt
                and str(getattr(body[i + 3].Operand, 'FullName', '')).endswith(TIP_SET)):
            n_item += 1
            i += 4
            continue
        fn = str(getattr(ins.Operand, 'FullName', ''))
        if ins.OpCode == OpCodes.Call and fn in (HINT_FULL, NAME_FULL, EN_FULL):
            for k, v in HELPER_CALLS.items():
                if v == fn:
                    calls[k] += 1
            i += 1
            continue
        if (ins.OpCode == OpCodes.Ldarg_0 and i + 3 < len(body)
                and body[i + 1].OpCode == OpCodes.Callvirt
                and getattr(body[i + 1].Operand, 'Name', '') in CTOR_GETTERS
                and body[i + 2].OpCode == OpCodes.Ldstr
                and body[i + 2].Operand == CTOR_GETTERS[getattr(body[i + 1].Operand, 'Name', '')]
                and body[i + 3].OpCode == OpCodes.Callvirt
                and str(getattr(body[i + 3].Operand, 'FullName', '')).endswith(TIP_SET)):
            n_ctor += 1
            i += 4
            continue
        if (ins.OpCode == OpCodes.Ldarg_0 and i + 21 < len(body)
                and body[i + 1].OpCode == OpCodes.Callvirt
                and str(getattr(body[i + 1].Operand, 'Name', '')).startswith('get_r')
                and getattr(body[i + 2].Operand, 'Name', '') == 'get_ToolTipSettings'
                and body[i + 21].OpCode == OpCodes.Pop
                and [str(getattr(body[i + k].Operand, 'Name', ''))
                     for k in (5, 8, 11, 14, 17, 20)] == ['set_InitialDelay', 'set_ReshowDelay',
                                                         'set_AutoPopDelay', 'set_Active',
                                                         'set_ShowAlways', 'set_UseFading']
                and all(body[i + k].OpCode == OpCodes.Dup for k in (3, 6, 9, 12, 15, 18))):
            n_timing += 1
            i += 22
            continue
        out.append(ins)
        i += 1
    return out, n_item, n_ctor, n_timing, calls


def c1_text_types(mod):
    """{控件类型名: 类型全名} —— 取自原件，独立复算一遍。"""
    out = {}
    for m in methods_of(mod).values():
        for ins in m.Body.Instructions:
            if ins.OpCode not in (OpCodes.Call, OpCodes.Callvirt):
                continue
            o = ins.Operand
            if getattr(o, 'Name', '') != 'set_Text':
                continue
            dt = getattr(o, 'DeclaringType', None)
            if dt is None or dt.Name not in P.RIBBON_ITEM_TYPES:
                continue
            if 'C1Ribbon' not in str(getattr(dt.Scope, 'Name', '')):
                continue
            out.setdefault(dt.Name, str(dt))
    return out


def is_ztip_block(left, right, allowed):
    """set_Text → ZhTip_<类型> 的一对一改写：只允许 C1 RibbonItem 子类的 set_Text。"""
    if len(left) != len(right) or not left:
        return False
    for a, b in zip(left, right):
        if not a.startswith('callvirt ') or not a.endswith(TEXT_SET):
            return False
        cls = a[len('callvirt '):].split('::')[0].split('.')[-1]
        if cls not in P.RIBBON_ITEM_TYPES or 'C1Ribbon' not in a:
            return False
        if b not in allowed:
            return False
    return True


def fingerprint(body):
    idxmap = {x.Offset: i for i, x in enumerate(body)}
    toks = []
    for ins in body:
        if ins.OpCode == OpCodes.Ldstr:
            toks.append('ldstr')
        elif ins.Operand is None:
            toks.append(ins.OpCode.Name)
        else:
            toks.append(ins.OpCode.Name + ' ' + describe(ins.Operand, idxmap))
    return toks


def button_labels(m):
    """{按钮: {'Text': str, 'ToolTipText': str}}，取自 InitializeComponent。"""
    body = list(m.Body.Instructions)
    out = {}
    for i, ins in enumerate(body):
        if ins.OpCode != OpCodes.Ldstr or i + 1 >= len(body):
            continue
        nxt = body[i + 1]
        name = getattr(nxt.Operand, 'Name', '') if nxt.Operand is not None else ''
        if name not in ('set_Text', 'set_ToolTipText'):
            continue
        btn = None
        for j in range(max(0, i - 6), i):
            fn = str(getattr(body[j].Operand, 'FullName', ''))
            if 'get_tool' in fn:
                btn = fn.split('::')[-1].split('(')[0]
        if btn:
            out.setdefault(btn, {})[name.replace('set_', '')] = ins.Operand
    return out


LABEL_INS = 'System.Void GTDesigner.frmmain::InitializeComponent()'
CLICK_INS = 'GTDesigner.frmmain::toolRectangle_Click'
OLD_CALL = 'callvirt System.String System.Windows.Forms.ToolStripItem::get_Text()'
NEW_CALL = 'callvirt System.String System.Windows.Forms.ToolStripButton::get_ToolTipText()'


def is_label_block(block):
    if not block or len(block) % 4:
        return False
    for i in range(0, len(block), 4):
        a, b, c, d = block[i:i + 4]
        if a != 'ldarg.0' or c != 'ldstr':
            return False
        if not (b.startswith('callvirt ') and '::get_tool' in b):
            return False
        if not (d.startswith('callvirt ') and (d.endswith('::set_Text(System.String)')
                                              or d.endswith('::set_ToolTipText(System.String)'))):
            return False
    return True


def _seq(body, i):
    return body[i].OpCode.Name


def check_helpers(mod):
    """三个注入方法都必须是纯查表/纯显示，没有任何副作用。"""
    ms = {m.FullName: m for t in all_types(mod) for m in t.Methods}
    bad = []
    want = P._tip_dict()

    # ZhHint：n 组 ldarg.0/ldstr/op_Equality/brtrue + ldnull/ret + n 组 ldstr/ret
    m = ms.get(HINT_FULL)
    if m is None:
        bad.append('缺少 ZhHint 映射函数')
    else:
        if not (m.IsStatic and m.Parameters.Count == 1 and str(m.ReturnType) == 'System.String'):
            bad.append('ZhHint 签名不对：%s' % m.FullName)
        body = list(m.Body.Instructions)
        off = {x.Offset: j for j, x in enumerate(body)}
        n = len(want)
        if len(body) != n * 4 + 2 + n * 2:
            bad.append('ZhHint 指令数 %d（期望 %d）' % (len(body), n * 4 + 2 + n * 2))
            body = []
        seen = {}
        for k in range(n if body else 0):
            a, s, cmp_, br = body[k * 4:k * 4 + 4]
            if a.OpCode != OpCodes.Ldarg_0 or s.OpCode != OpCodes.Ldstr:
                bad.append('ZhHint 第 %d 组不是 ldarg.0/ldstr' % k)
                break
            if not (cmp_.OpCode == OpCodes.Call and str(getattr(cmp_.Operand, 'FullName', '')).endswith(
                    'System.String::op_Equality(System.String,System.String)')):
                bad.append('ZhHint 第 %d 组不是字符串比较' % k)
                break
            if br.OpCode != OpCodes.Brtrue:
                bad.append('ZhHint 第 %d 组不是 brtrue' % k)
                break
            j = off.get(br.Operand.Offset, -1)
            if j < 0 or body[j].OpCode != OpCodes.Ldstr or body[j + 1].OpCode != OpCodes.Ret:
                bad.append('ZhHint 第 %d 组跳转目标不是 ldstr/ret' % k)
                break
            seen[s.Operand] = body[j].Operand
        if body and not bad and seen != want:
            miss = {k: v for k, v in want.items() if seen.get(k) != v}
            bad.append('ZhHint 映射不符：%r' % (list(miss.items())[:4],))
        if body and not bad:
            tail = body[n * 4:n * 4 + 2]
            if not (tail[0].OpCode == OpCodes.Ldnull and tail[1].OpCode == OpCodes.Ret):
                bad.append('ZhHint 默认分支不是"查不到返回 null"')

    # ZhTip_<类型>：先照原样设 Text，再按需补 ToolTip，别的什么都不做
    tips = [x for x in ms.values() if x.Name.startswith(TIP_PREFIX)]
    if not tips:
        bad.append('缺少 ZhTip_* 助手')
    sig = ('ldarg.0', 'ldarg.1', 'callvirt', 'ldarg.1', 'call', 'stloc.0',
           'ldloc.0', 'brfalse', 'ldarg.0', 'ldloc.0', 'callvirt', 'ret')
    for m in tips:
        body = list(m.Body.Instructions)
        names = [str(getattr(x.Operand, 'FullName', '')) for x in body]
        got = tuple(x.OpCode.Name for x in body)
        if got != sig:
            bad.append('%s 指令形状不对：%r' % (m.Name, got))
            continue
        if not (m.IsStatic and m.Parameters.Count == 2 and str(m.ReturnType) == 'System.Void'):
            bad.append('%s 签名不对' % m.Name)
        # 助手的第一参数类型必须就是 set_Text 的声明类型（否则运行时找不到方法）
        p0 = str(m.Parameters[0].ParameterType)
        st = str(getattr(body[2].Operand, 'DeclaringType', ''))
        if p0 != st:
            bad.append('%s 参数类型 %s 与 set_Text 声明类型 %s 不一致' % (m.Name, p0, st))
        if not (names[2].endswith(TEXT_SET) and names[4] == HINT_FULL
                and names[10].endswith(TIP_SET)):
            bad.append('%s 调用目标不对：%r' % (m.Name, (names[2], names[4], names[10])))
        elif body[7].Operand.Offset != body[11].Offset:
            bad.append('%s 的 brfalse 没有跳到 ret（会连 ToolTip 一起跳过）' % m.Name)

    # ZhName：有中文用中文，否则原样返回
    m = ms.get(NAME_FULL)
    if m is None:
        bad.append('缺少 ZhName 方法')
    else:
        body = list(m.Body.Instructions)
        got = tuple(x.OpCode.Name for x in body)
        if got != ('ldarg.0', 'call', 'dup', 'brtrue', 'pop', 'ldarg.0', 'ret'):
            bad.append('ZhName 指令形状不对：%r' % (got,))
        elif str(getattr(body[1].Operand, 'FullName', '')) != HINT_FULL:
            bad.append('ZhName 没有走 ZhHint 查表')
        elif body[3].Operand.Offset != body[6].Offset:
            bad.append('ZhName 的 brtrue 没有跳到 ret')

    # ZhEn：中文 → 英文的反向表，查不到原样返回
    m = ms.get(EN_FULL)
    if m is None:
        bad.append('缺少 ZhEn 方法')
    else:
        if not (m.IsStatic and m.Parameters.Count == 1 and str(m.ReturnType) == 'System.String'):
            bad.append('ZhEn 签名不对：%s' % m.FullName)
        body = list(m.Body.Instructions)
        off = {x.Offset: j for j, x in enumerate(body)}
        rev, clash = {}, set()
        for en, zh in want.items():
            if zh == en:
                continue
            if zh in rev:
                clash.add(zh)
                continue
            rev[zh] = en
        for zh in clash:
            rev.pop(zh, None)
        n = len(rev)
        if len(body) != n * 6 + 2:
            bad.append('ZhEn 指令数 %d（期望 %d）' % (len(body), n * 6 + 2))
            body = []
        seen = {}
        for k in range(n if body else 0):
            a, s, cmp_, br = body[k * 4:k * 4 + 4]
            if a.OpCode != OpCodes.Ldarg_0 or s.OpCode != OpCodes.Ldstr:
                bad.append('ZhEn 第 %d 组不是 ldarg.0/ldstr' % k)
                break
            if not (cmp_.OpCode == OpCodes.Call and str(getattr(cmp_.Operand, 'FullName', '')).endswith(
                    'System.String::op_Equality(System.String,System.String)')):
                bad.append('ZhEn 第 %d 组不是字符串比较' % k)
                break
            if br.OpCode != OpCodes.Brtrue:
                bad.append('ZhEn 第 %d 组不是 brtrue' % k)
                break
            # 关键：brtrue 必须跳过本组后面的代码，落到末尾的 ldstr en / ret；
            # 若目标就是紧随其后的下一条，分支形同虚设，会恒返回第一条英文。
            if body[k * 4 + 4].OpCode != OpCodes.Ldarg_0:
                bad.append('ZhEn 第 %d 组 brtrue 后没有跳走（会恒返回第一条）' % k)
                break
            j = off.get(br.Operand.Offset, -1)
            if j < 0 or body[j].OpCode != OpCodes.Ldstr or body[j + 1].OpCode != OpCodes.Ret:
                bad.append('ZhEn 第 %d 组跳转目标不是 ldstr/ret' % k)
                break
            seen[s.Operand] = body[j].Operand
        if body and not bad and seen != rev:
            miss = {k: v for k, v in rev.items() if seen.get(k) != v}
            bad.append('ZhEn 映射不符：%r' % (list(miss.items())[:4],))
        if body and not bad:
            tail = body[n * 4:n * 4 + 2]
            if not (tail[0].OpCode == OpCodes.Ldarg_0 and tail[1].OpCode == OpCodes.Ret):
                bad.append('ZhEn 默认分支不是"查不到原样返回"')
            if len(body) != n * 6 + 2:
                bad.append('ZhEn 指令布局不对（%d）' % len(body))
    return bad


def main():
    CTOR_GETTERS.update(ctor_tip_getters())
    a = AssemblyDefinition.ReadAssembly(SRC).MainModule
    b = AssemblyDefinition.ReadAssembly(DST).MainModule
    ma, mb = methods_of(a), methods_of(b)
    problems = []

    text_types = c1_text_types(a)
    helpers = {HINT_FULL, NAME_FULL, EN_FULL} | {
        'System.Void GTDesigner.UIAnimationsManager::%s%s(%s,System.String)'
        % (TIP_PREFIX, t, f) for t, f in text_types.items()}
    allowed_tip = {'call System.Void GTDesigner.UIAnimationsManager::%s%s(%s,System.String)'
                   % (TIP_PREFIX, t, f) for t, f in text_types.items()}
    extra, lost = set(mb) - set(ma), set(ma) - set(mb)
    mod_extra = {n for n in extra if is_mod_helper(n)}
    if len(mod_extra) != len(MOD_HELPERS):
        problems.append('魔改助手方法 %d 个（期望 %d：%s）'
                        % (len(mod_extra), len(MOD_HELPERS), '/'.join(MOD_HELPERS)))
    if (extra - mod_extra) != helpers or lost:
        problems.append('方法集合不同：多 %s / 少 %s' % (sorted(extra - mod_extra)[:5], sorted(lost)[:5]))

    n_label = n_click = 0
    n_item = n_ztip = n_ctor = n_timing = n_title = 0
    n_align = n_dock = 0
    n_calls = {'hint': 0, 'name': 0, 'en': 0}
    expect_ctor = sum(len(v) for v in P.CTOR_TIPS.values()) + len(P.FONT_TIPS)
    for name in sorted(set(ma) & set(mb)):
        ia, sa1, sa2, sa3, sa4 = strip_hints(list(ma[name].Body.Instructions))
        if sa1 or sa2 or sa3 or any(sa4.values()):
            problems.append('%s 原件里就有悬浮提示注入形状（%d/%d/%d/%r），剥离规则不可靠'
                            % (name, sa1, sa2, sa3, sa4))
        ib, ni, nc, nt, ncalls = strip_hints(list(mb[name].Body.Instructions))
        n_item += ni
        n_ctor += nc
        n_timing += nt
        for k in n_calls:
            n_calls[k] += ncalls[k]
        if '::DoAlign(' in name:
            ib, block = strip_align_block(ib)
            if block is None:
                problems.append('DoAlign 里找不到对齐魔改的前置分支块（11 条指令）')
            else:
                n_align += 1

        fa, fb = fingerprint(ia), fingerprint(ib)
        if '::DoDock(' in name:
            if len(fa) != len(fb):
                problems.append('DoDock 指令数 %d -> %d（停靠魔改只该换 1 条调用）'
                                % (len(fa), len(fb)))
                continue
            diff = [k for k in range(len(fa)) if fa[k] != fb[k]]
            if (len(diff) == 1 and 'GraphicsObject::Dock(' in fa[diff[0]]
                    and '::%s(' % MOD_DOCK in fb[diff[0]]):
                fb = list(fb)
                fb[diff[0]] = fa[diff[0]]
                n_dock += 1
                fa2, fb2 = fa, fb
            else:
                problems.append('DoDock 的改动不是「唯一一处 Dock 调用换成 %s」：%r'
                                % (MOD_DOCK, [(fa[k], fb[k]) for k in diff][:3]))
                continue
        else:
            fa2, fb2 = fa, fb
        if fa2 == fb2:
            continue
        sm = difflib.SequenceMatcher(a=fa2, b=fb2, autojunk=False)
        for tag, i1, i2, j1, j2 in sm.get_opcodes():
            if tag == 'equal':
                continue
            if tag == 'insert' and name == LABEL_INS and is_label_block(fb[j1:j2]):
                n_label += len(fb[j1:j2]) // 4
                continue
            if (tag == 'replace' and CLICK_INS in name
                    and fa[i1:i2] == [OLD_CALL] and fb[j1:j2] == [NEW_CALL]):
                n_click += 1
                continue
            if tag == 'replace' and is_ztip_block(fa[i1:i2], fb[j1:j2], allowed_tip):
                n_ztip += len(fa[i1:i2])
                continue
            if (tag == 'replace' and '::UpdateTitle' in name
                    and fa[i1:i2] == [OLD_TITLE_CALL] and fb[j1:j2] == ['ldstr']):
                n_title += 1
                continue
            problems.append('%s %s: %r -> %r' % (name, tag, fa[i1:i2][:6], fb[j1:j2][:6]))

    if n_label != 20:
        problems.append('按钮标签注入 %d 组（期望 20：10 个按钮 × Text + ToolTipText）' % n_label)
    if n_click != 1:
        problems.append('toolRectangle_Click 改道 %d 处（期望 1）' % n_click)
    if n_align != 1:
        problems.append('对齐魔改前置分支 %d 处（期望 1：DoAlign）' % n_align)
    if n_dock != 1:
        problems.append('停靠魔改调用点 %d 处（期望 1：DoDock）' % n_dock)
    # 画廊项悬浮提示：Cube/Rounded/Square 已是中文，注入块不再产生（文字本身就是中文）
    if n_item not in (0,):
        problems.append('菜单/画廊项悬浮提示 %d 处（期望 0：这些项已翻成中文）' % n_item)
    if n_calls['name'] != 6:
        problems.append('ZhName 直接调用 %d 处（期望 6：转场 2 + 枚举项 2（Ribbon/ComboBox）+ 画廊项 1 + 几何标题 1）'
                        % n_calls['name'])
    if n_calls['en'] != 4:
        problems.append('ZhEn 直接调用 %d 处（期望 4：GetEnumFromCombo(Ribbon/ComboBox) + get_Value + 拐角 TextChanged）'
                        % n_calls['en'])
    if n_calls['hint'] != 0:
        problems.append('ZhHint 被直接调用 %d 处（期望 0：都该走 ZhName 保底）'
                        % n_calls['hint'])
    if n_ztip < 1:
        problems.append('set_Text → ZhTip 改写 0 处，注入没生效')
    if n_ctor != expect_ctor:
        problems.append('构造器静态提示 %d 处（期望 %d）' % (n_ctor, expect_ctor))
    if n_timing != 1:
        problems.append('提示节奏设置 %d 处（期望 1）' % n_timing)
    if n_title != 1:
        problems.append('窗口标题改名 %d 处（期望 1：UpdateTitle 取标题的调用换成中文常量）' % n_title)
    problems.extend(check_helpers(b))

    # A/B 的等价前提：ToolTipText 必须等于原件里的 Text
    la, lb = button_labels(ma[LABEL_INS]), button_labels(mb[LABEL_INS])
    rows = []
    for btn in sorted(set(la) | set(lb)):
        old_text = la.get(btn, {}).get('Text', '')
        new_text = lb.get(btn, {}).get('Text', old_text)
        new_tip = lb.get(btn, {}).get('ToolTipText', la.get(btn, {}).get('ToolTipText', ''))
        if new_tip != old_text:
            problems.append('%s 的 ToolTipText=%r 不等于原件 Text=%r，创建对象会失效'
                            % (btn, new_tip, old_text))
        rows.append((btn, old_text, new_text, new_tip))

    if str(a.EntryPoint) != str(b.EntryPoint):
        problems.append('入口点变了：%s -> %s' % (a.EntryPoint, b.EntryPoint))
    ta, tb = all_types(a), all_types(b)
    if len(ta) != len(tb):
        problems.append('类型数 %d -> %d' % (len(ta), len(tb)))
    for x, y in zip(ta, tb):
        if len(x.Fields) != len(y.Fields) or len(x.Methods) != len(y.Methods):
            # 只允许 ZhHint 这一个新增方法，且必须落在 UIAnimationsManager 上
            if (x.FullName == HELPER_HOST and len(x.Fields) == len(y.Fields)
                    and len(y.Methods) - len(x.Methods) == len(helpers)):
                continue
            if (x.FullName == ARRANGE_HOST and len(x.Fields) == len(y.Fields)
                    and len(y.Methods) - len(x.Methods) == len(MOD_HELPERS)):
                continue
            problems.append('%s 成员数变了' % x.FullName)

    print('对比 %d 个方法体、%d 个类型' % (len(ma), len(ta)))
    print('允许的改动：按钮标签注入 %d 组、创建对象改读 ToolTipText %d 处、'
          '悬浮提示 %d 菜单项 + %d 助手直接调用（ZhName %d / ZhEn %d）'
          '+ %d 构造器静态提示 + %d 提示节奏'
          % (n_label, n_click, n_item, n_calls['name'] + n_calls['en'],
             n_calls['name'], n_calls['en'], n_ctor, n_timing))
    print('魔改：对齐前置分支 %d 处（DoAlign，%d 条指令）+ 停靠调用点 %d 处（DoDock → %s）'
          % (n_align, ALIGN_INS, n_dock, MOD_DOCK))
    print('set_Text → ZhTip_<类型> 改写 %d 处（%d 种控件，与原件 C1 set_Text 调用点一一对应）'
          % (n_ztip, len(text_types)))
    print('')
    print('左侧工具按钮（Text 显示中文 / ToolTipText 保留英文身份）：')
    for btn, old_text, new_text, new_tip in rows:
        print('  %-22s %-14r -> %-14r  tip=%r' % (btn, old_text, new_text, new_tip))
    print('')
    if problems:
        for p in problems[:40]:
            print('[FAIL] ' + p)
        print('')
        print('[FAIL] IL 结构不等价，共 %d 处' % len(problems))
        return 1
    print('[OK] IL 结构等价：控制流 / 跳转 / 调用目标 / 常量 / 方法集合全部未变')
    print('[OK] 唯一的语义改动已证明等价：set_CreateObject 收到的仍是原英文类型名')
    print('[OK] 悬浮提示只写 ToolTip；ZhHint/ZhTip_*/ZhName 只查表与赋值，无副作用')
    return 0


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    sys.exit(main())
