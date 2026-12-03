# -*- coding: utf-8 -*-
"""mod_align.py -- GT 字幕「对齐到选定图层」实验性魔改

给 UIArrangeManager 加 2 个私有静态助手：
  GtAlignDelta(mode, refRect, b, out dx, out dy)   查表算偏移（纯数学、只吃 float，可单测）
  GtAlignSelf(objs, mode)                          以选区并集为参照逐个对象平移
并在 DoAlign 开头插入前置分支：选中 >= 2 个 -> 新逻辑；== 1 个 -> 原逻辑（对齐画布）。
效果等价于 Photoshop：选中两个以上图层后点「左对齐」，最左的不动，其它贴上去。

签名里刻意不出现 GraphicsVector2 / GraphicsRectangleF 之外的引擎结构：
GraphicsVector2 作为返回类型会让 .NET 在加载 GTDesigner 里的 TypeRef 时报
"因值类型不匹配而未能加载类型 GraphicsEngine.GraphicsVector2"，所以改成 out float。
"""
import os
import sys

try:
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import clr
import _cecil

_cecil.load(clr, os.path.join(HERE, "lib", "Mono.Cecil.dll"))
from System import Double, Int32, Single
from Mono.Cecil import (AssemblyDefinition, ByReferenceType, FieldReference, MethodAttributes,
                        MethodDefinition, MethodReference, ParameterDefinition,
                        TypeReference)
from Mono.Cecil.Cil import Instruction, OpCodes, VariableDefinition
from Mono.Cecil.Rocks import MethodBodyRocks

HELPER_SELF = "GtAlignSelf"
HELPER_DELTA = "GtAlignDelta"


class Emitter(object):
    """label 用 nop 占位，必须两遍 build（先收集 label 再生成分支）"""

    def __init__(self):
        self.items = []

    def op(self, opcode, operand=None):
        self.items.append(("op", opcode, operand))

    def label(self, name):
        self.items.append(("label", name))

    def br(self, opcode, target):
        self.items.append(("br", opcode, target))

    def build(self):
        marks = {}
        for it in self.items:
            if it[0] == "label":
                marks[it[1]] = Instruction.Create(OpCodes.Nop)
        body = []
        for it in self.items:
            if it[0] == "label":
                body.append(marks[it[1]])
            elif it[0] == "op":
                ins = (Instruction.Create(it[1]) if it[2] is None
                       else Instruction.Create(it[1], it[2]))
                body.append(ins)
            else:
                tgt = it[2]
                if not isinstance(tgt, Instruction):
                    tgt = marks[tgt]
                body.append(Instruction.Create(it[1], tgt))
        return body


def walk_types(t):
    yield t
    for n in t.NestedTypes:
        for x in walk_types(n):
            yield x


def all_types(mod):
    out = []
    for t in mod.Types:
        out.extend(walk_types(t))
    return out


def collect_refs(mod):
    refs = {}
    for t in all_types(mod):
        for m in t.Methods:
            if not m.HasBody:
                continue
            for ins in m.Body.Instructions:
                o = ins.Operand
                if isinstance(o, (MethodReference, FieldReference)):
                    refs.setdefault(str(o.DeclaringType.Name) + "::" + o.Name, o)
    return refs


def _round(mod):
    math_t = TypeReference("System", "Math", mod, mod.TypeSystem.CoreLibrary)
    mr = MethodReference("Round", mod.TypeSystem.Double, math_t)
    mr.Parameters.Add(ParameterDefinition(mod.TypeSystem.Double))
    return mr


def add_helpers(asm):
    mod = asm.MainModule
    refs = collect_refs(mod)
    single = mod.TypeSystem.Single
    int32 = mod.TypeSystem.Int32
    void = mod.TypeSystem.Void

    # 关键（踩过）：GraphicsRectangleF 的 TypeReference **必须从既有元数据里取**
    # （GetExtent 的返回类型），不要 TypeReference("GraphicsEngine", name, mod, ge_ref)
    # 手拼 —— 那条路会让 Scope 变成 GTDesigner 主模块，运行时抛
    # "因值类型不匹配而未能从程序集"GTDesigner, Version=6.0.0.3..."加载类型
    # "GraphicsEngine.GraphicsRectangleF""。局部变量类型也算签名，一样会炸。
    single_ref = ByReferenceType(single)
    get_extent = refs["GraphicsObject::GetExtent"]
    go_t = get_extent.DeclaringType
    rect_t = get_extent.ReturnType
    get_x, set_x = refs["GraphicsObject::get_X"], refs["GraphicsObject::set_X"]
    get_y, set_y = refs["GraphicsObject::get_Y"], refs["GraphicsObject::set_Y"]
    get_transformed = MethodReference("GetTransformedBounds", rect_t, go_t)
    get_transformed.HasThis = True

    arrange = [t for t in all_types(mod) if t.Name == "UIArrangeManager"][0]
    do_align = [m for m in arrange.Methods if m.Name == "DoAlign"][0]
    align_t = do_align.Parameters[0].ParameterType

    f_x = FieldReference("X", single, rect_t)
    f_y = FieldReference("Y", single, rect_t)
    f_w = FieldReference("Width", single, rect_t)
    f_h = FieldReference("Height", single, rect_t)

    def new_method(name, ret, params):
        h = MethodDefinition(name, MethodAttributes.Private | MethodAttributes.Static
                             | MethodAttributes.HideBySig, ret)
        for pn, pt in params:
            p = ParameterDefinition(pt)
            p.Name = pn
            h.Parameters.Add(p)
        arrange.Methods.Add(h)
        h.Body.InitLocals = True
        h.Body.MaxStackSize = 8
        return h

    def append(h, ins):
        ilp = h.Body.GetILProcessor()
        for i in ins:
            ilp.Append(i)

    # ── GtAlignDelta(mode, rx,ry,rw,rh, bx,by,bw,bh, out dx, out dy) ──
    # 全部用原语类型：签名里出现引擎的 struct 会让 .NET 在加载 GTDesigner 的
    # TypeRef 时报 "因值类型不匹配而未能加载类型 ...GraphicsRectangleF"。
    d_params = [("mode", int32)]
    for n in ("rx", "ry", "rw", "rh", "bx", "by", "bw", "bh"):
        d_params.append((n, single))
    d_params.append(("dx", single_ref))
    d_params.append(("dy", single_ref))
    delta = new_method(HELPER_DELTA, void, d_params)
    a = delta.Parameters      # a[0]=mode .. a[8]=bh, a[9]=dx(address), a[10]=dy(address)

    def fld(idx):
        e.op(OpCodes.Ldarg, a[idx])

    def out_addr(idx):
        """out 参数是 float&：必须 ldarg 拿地址再 stind.r4，不能用 starg"""
        e.op(OpCodes.Ldarg, a[idx])

    def half_top(hi, lo):                      # hi + Round((hi - lo)/2)
        e.op(OpCodes.Ldarg, a[hi - 2])          # 对应 rx / ry
        e.op(OpCodes.Ldarg, a[hi]); e.op(OpCodes.Ldarg, a[lo])
        e.op(OpCodes.Sub)
        e.op(OpCodes.Conv_R8); e.op(OpCodes.Ldc_R8, Double(2.0)); e.op(OpCodes.Div)
        e.op(OpCodes.Call, _round(mod))
        e.op(OpCodes.Conv_R4)
        e.op(OpCodes.Add)

    e = Emitter()
    out_addr(9); e.op(OpCodes.Ldc_R4, Single(0.0)); e.op(OpCodes.Stind_R4)
    out_addr(10); e.op(OpCodes.Ldc_R4, Single(0.0)); e.op(OpCodes.Stind_R4)
    for k in range(6):
        e.op(OpCodes.Ldarg, a[0])
        e.op(OpCodes.Ldc_I4, Int32(k + 1))     # GraphicsAlign: Left=1 .. Bottom=6
        e.br(OpCodes.Beq, "L%d" % k)
    e.br(OpCodes.Br, "LDONE")
    # Left: rx - bx
    e.label("L0")
    out_addr(9); fld(1); fld(5); e.op(OpCodes.Sub); e.op(OpCodes.Stind_R4)
    e.br(OpCodes.Br, "LDONE")
    # Center: rx + Round((rw - bw)/2) - bx
    e.label("L1")
    out_addr(9); half_top(3, 7); fld(5); e.op(OpCodes.Sub); e.op(OpCodes.Stind_R4)
    e.br(OpCodes.Br, "LDONE")
    # Right: (rx+rw) - (bx+bw)
    e.label("L2")
    out_addr(9)
    fld(1); fld(3); e.op(OpCodes.Add)
    fld(5); fld(7); e.op(OpCodes.Add)
    e.op(OpCodes.Sub); e.op(OpCodes.Stind_R4)
    e.br(OpCodes.Br, "LDONE")
    # Top: ry - by
    e.label("L3")
    out_addr(10); fld(2); fld(6); e.op(OpCodes.Sub); e.op(OpCodes.Stind_R4)
    e.br(OpCodes.Br, "LDONE")
    # Middle: ry + Round((rh - bh)/2) - by
    e.label("L4")
    out_addr(10); half_top(4, 8); fld(6); e.op(OpCodes.Sub); e.op(OpCodes.Stind_R4)
    e.br(OpCodes.Br, "LDONE")
    # Bottom: (ry+rh) - (by+bh)
    e.label("L5")
    out_addr(10)
    fld(2); fld(4); e.op(OpCodes.Add)
    fld(6); fld(8); e.op(OpCodes.Add)
    e.op(OpCodes.Sub); e.op(OpCodes.Stind_R4)
    e.label("LDONE")
    e.op(OpCodes.Ret)
    append(delta, e.build())

    # ── GtAlignSelf(objs, mode) ──────────────────────────────────────
    self_m = new_method(HELPER_SELF, void,
                        [("objs", get_extent.Parameters[0].ParameterType),
                         ("mode", align_t)])
    i_loc = VariableDefinition(int32)
    union = VariableDefinition(rect_t)
    obj_loc = VariableDefinition(go_t)
    b_loc = VariableDefinition(rect_t)
    dx_loc = VariableDefinition(single)
    dy_loc = VariableDefinition(single)
    for v in (i_loc, union, obj_loc, b_loc, dx_loc, dy_loc):
        self_m.Body.Variables.Add(v)

    e = Emitter()
    e.op(OpCodes.Ldarg_0)
    e.br(OpCodes.Brfalse, "RET")
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Ldlen); e.op(OpCodes.Conv_I4)
    e.br(OpCodes.Brfalse, "RET")
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Ldc_I4_1); e.op(OpCodes.Call, get_extent)
    e.op(OpCodes.Stloc, union)
    e.op(OpCodes.Ldc_I4_0); e.op(OpCodes.Stloc, i_loc)
    e.label("LOOP")
    e.op(OpCodes.Ldloc, i_loc)
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Ldlen); e.op(OpCodes.Conv_I4)
    e.br(OpCodes.Bge, "END")
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Ldloc, i_loc); e.op(OpCodes.Ldelem_Ref)
    e.op(OpCodes.Stloc, obj_loc)
    e.op(OpCodes.Ldloc, obj_loc); e.op(OpCodes.Callvirt, get_transformed)
    e.op(OpCodes.Stloc, b_loc)
    # delta 只吃原语：把并集与自身包围盒的 8 个 float 依次压栈
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Conv_I4)
    e.op(OpCodes.Ldloc, union); e.op(OpCodes.Ldfld, f_x)
    e.op(OpCodes.Ldloc, union); e.op(OpCodes.Ldfld, f_y)
    e.op(OpCodes.Ldloc, union); e.op(OpCodes.Ldfld, f_w)
    e.op(OpCodes.Ldloc, union); e.op(OpCodes.Ldfld, f_h)
    e.op(OpCodes.Ldloc, b_loc); e.op(OpCodes.Ldfld, f_x)
    e.op(OpCodes.Ldloc, b_loc); e.op(OpCodes.Ldfld, f_y)
    e.op(OpCodes.Ldloc, b_loc); e.op(OpCodes.Ldfld, f_w)
    e.op(OpCodes.Ldloc, b_loc); e.op(OpCodes.Ldfld, f_h)
    e.op(OpCodes.Ldloca, dx_loc); e.op(OpCodes.Ldloca, dy_loc)
    e.op(OpCodes.Call, delta)
    e.op(OpCodes.Ldloc, obj_loc)
    e.op(OpCodes.Ldloc, obj_loc); e.op(OpCodes.Callvirt, get_x)
    e.op(OpCodes.Ldloc, dx_loc); e.op(OpCodes.Add)
    e.op(OpCodes.Callvirt, set_x)
    e.op(OpCodes.Ldloc, obj_loc)
    e.op(OpCodes.Ldloc, obj_loc); e.op(OpCodes.Callvirt, get_y)
    e.op(OpCodes.Ldloc, dy_loc); e.op(OpCodes.Add)
    e.op(OpCodes.Callvirt, set_y)
    e.op(OpCodes.Ldloc, i_loc); e.op(OpCodes.Ldc_I4_1); e.op(OpCodes.Add)
    e.op(OpCodes.Stloc, i_loc)
    e.br(OpCodes.Br, "LOOP")
    e.label("END")
    e.label("RET")
    e.op(OpCodes.Ret)
    append(self_m, e.build())

    return do_align, self_m


def patch_do_align(do_align, helper):
    body = do_align.Body
    MethodBodyRocks.SimplifyMacros(body)
    ins = list(body.Instructions)
    add_undo_at = None
    for i, x in enumerate(ins):
        o = x.Operand
        if isinstance(o, MethodReference) and o.Name == "AddUndo":
            add_undo_at = i
            break
    if add_undo_at is None:
        raise SystemExit("DoAlign 里找不到 AddUndo")
    anchor = ins[add_undo_at + 1]

    m_objects_ref = None
    done_target = None
    for x in ins[add_undo_at + 1:]:
        o = x.Operand
        if m_objects_ref is None and isinstance(o, FieldReference) and o.Name == "m_Objects":
            m_objects_ref = o
        if isinstance(o, MethodReference) and o.Name == "DoSelectedObjectsChanged":
            j = ins.index(x)
            done_target = ins[j - 2]
            if not str(done_target.OpCode.Name).startswith("ldarg"):
                raise SystemExit("DoSelectedObjectsChanged 前一条不是 ldarg，中止")
            break
    if m_objects_ref is None or done_target is None:
        raise SystemExit("DoAlign 里找不到 m_Objects / DoSelectedObjectsChanged")

    e = Emitter()
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Ldfld, m_objects_ref)
    e.op(OpCodes.Ldlen); e.op(OpCodes.Conv_I4); e.op(OpCodes.Ldc_I4_2)
    e.br(OpCodes.Blt, anchor)               # blt = len < 2 -> 原逻辑（对齐画布）；写 1 就是 len<1，单选也会进新逻辑
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Ldfld, m_objects_ref)
    e.op(OpCodes.Ldarg_1)
    e.op(OpCodes.Call, helper)
    e.br(OpCodes.Br, done_target)           # 跳过原逻辑
    new_ins = e.build()
    ilp = body.GetILProcessor()
    for x in new_ins:
        ilp.InsertBefore(anchor, x)
    MethodBodyRocks.OptimizeMacros(body)
    return len(new_ins)


def main(src, dst):
    asm = AssemblyDefinition.ReadAssembly(src)
    do_align, helper = add_helpers(asm)
    n = patch_do_align(do_align, helper)
    asm.Write(dst)
    print("DoAlign 插入 %d 条指令；新增 %s / %s" % (n, HELPER_SELF, HELPER_DELTA))
    print("输出:", dst)


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])