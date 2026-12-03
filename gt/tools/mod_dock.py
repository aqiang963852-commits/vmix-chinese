# -*- coding: utf-8 -*-
"""mod_dock.py -- 停靠去变形：贴边只挪位置，不拉尺寸（填充除外）

原版 GraphicsObject::Dock（在 GraphicsEngine.dll 里）除了贴边还会把对象拉伸到画布尺寸：
  顶部/底部 -> 宽度拉满画布；左/右 -> 高度拉满；填充 -> 宽高都拉满。
本脚本只改 GTDesigner.exe 里 UIArrangeManager::DoDock 的调用点，换成新助手 GtDockPos：
左/右/上/下 只平移（各自贴画布那条边，尺寸一点不动），填充仍走原 Dock（撑满本来就要改尺寸）。
GraphicsEngine.dll 一个字都不动 —— vMix 运行时用的还是原版引擎。
"""
import os
import sys

try:
    sys.stdout.reconfigure(encoding='utf-8')
except Exception:
    pass

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import clr
import _cecil

_cecil.load(clr, os.path.join(HERE, "lib", "Mono.Cecil.dll"))
from System import Int32
from Mono.Cecil import (AssemblyDefinition, FieldReference, MethodAttributes,
                        MethodDefinition, MethodReference, ParameterDefinition)
from Mono.Cecil.Cil import Instruction, OpCodes, VariableDefinition
from Mono.Cecil.Rocks import MethodBodyRocks

HELPER = "GtDockPos"


class Emitter(object):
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
                if it[2] is None:
                    body.append(Instruction.Create(it[1]))
                else:
                    body.append(Instruction.Create(it[1], it[2]))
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


def add_helper(asm):
    mod = asm.MainModule
    refs = collect_refs(mod)
    single = mod.TypeSystem.Single
    int32 = mod.TypeSystem.Int32
    void = mod.TypeSystem.Void

    get_extent = refs["GraphicsObject::GetExtent"]
    rect_t = get_extent.ReturnType          # 从元数据取，别手拼（手拼会写错 Scope -> TypeLoadException）
    go_t = get_extent.DeclaringType
    get_transformed = MethodReference("GetTransformedBounds", rect_t, go_t)
    get_transformed.HasThis = True
    get_locked = refs["GraphicsObject::get_Locked"]
    get_owner = refs["GraphicsObject::get_OwnerComposition"]
    dock_ref = refs["GraphicsObject::Dock"]
    align_ref = refs["GraphicsCompositionRenderBase::Align"]
    comp_t = align_ref.DeclaringType
    get_x, set_x = refs["GraphicsObject::get_X"], refs["GraphicsObject::set_X"]
    get_y, set_y = refs["GraphicsObject::get_Y"], refs["GraphicsObject::set_Y"]
    f_x = FieldReference("X", single, rect_t)
    f_y = FieldReference("Y", single, rect_t)

    arrange = [t for t in all_types(mod) if t.Name == "UIArrangeManager"][0]
    flags = MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig
    h = MethodDefinition(HELPER, flags, void)
    p0 = ParameterDefinition(go_t)
    p0.Name = "o"
    p1 = ParameterDefinition(dock_ref.Parameters[0].ParameterType)
    p1.Name = "t"
    h.Parameters.Add(p0)
    h.Parameters.Add(p1)
    arrange.Methods.Add(h)

    body = h.Body
    body.InitLocals = True
    body.MaxStackSize = 8
    loc_b = VariableDefinition(rect_t)
    loc_q = VariableDefinition(rect_t)
    loc_comp = VariableDefinition(comp_t)
    loc_mode = VariableDefinition(int32)
    for v in (loc_b, loc_q, loc_comp, loc_mode):
        body.Variables.Add(v)

    e = Emitter()
    e.op(OpCodes.Ldarg_0); e.br(OpCodes.Brfalse, "RET")
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Callvirt, get_locked); e.br(OpCodes.Brtrue, "RET")
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Ldc_I4_1); e.br(OpCodes.Beq, "FILL")    # Fill=1
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Callvirt, get_transformed); e.op(OpCodes.Stloc, loc_b)
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Callvirt, get_owner)
    e.op(OpCodes.Castclass, comp_t); e.op(OpCodes.Stloc, loc_comp)
    # GraphicsDock: Top=2 Left=3 Right=4 Bottom=5 -> GraphicsAlign: Left=1 Center=2 Right=3 Top=4 Middle=5 Bottom=6
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Ldc_I4_3); e.br(OpCodes.Beq, "MODE_L")
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Ldc_I4_4); e.br(OpCodes.Beq, "MODE_R")
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Ldc_I4, Int32(2)); e.br(OpCodes.Beq, "MODE_T")
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Ldc_I4, Int32(5)); e.br(OpCodes.Beq, "MODE_B")
    e.br(OpCodes.Br, "FILL")            # None/越界 -> 原 Dock（无副作用）
    e.label("MODE_L"); e.op(OpCodes.Ldc_I4_1); e.br(OpCodes.Br, "MODE_GO")
    e.label("MODE_R"); e.op(OpCodes.Ldc_I4_3); e.br(OpCodes.Br, "MODE_GO")
    e.label("MODE_T"); e.op(OpCodes.Ldc_I4_4); e.br(OpCodes.Br, "MODE_GO")
    e.label("MODE_B"); e.op(OpCodes.Ldc_I4, Int32(6))
    e.label("MODE_GO"); e.op(OpCodes.Stloc, loc_mode)
    # q = comp.Align(mode, 当前包围盒) —— 只比画布边，不改尺寸
    e.op(OpCodes.Ldloc, loc_comp); e.op(OpCodes.Ldloc, loc_mode); e.op(OpCodes.Ldloc, loc_b)
    e.op(OpCodes.Callvirt, align_ref); e.op(OpCodes.Stloc, loc_q)
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Ldc_I4_3); e.br(OpCodes.Beq, "MOVE_X")   # Left
    e.op(OpCodes.Ldarg_1); e.op(OpCodes.Ldc_I4_4); e.br(OpCodes.Beq, "MOVE_X")   # Right
    e.op(OpCodes.Ldarg_0)
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Callvirt, get_y)
    e.op(OpCodes.Ldloc, loc_q); e.op(OpCodes.Ldfld, f_y)
    e.op(OpCodes.Ldloc, loc_b); e.op(OpCodes.Ldfld, f_y)
    e.op(OpCodes.Sub); e.op(OpCodes.Add); e.op(OpCodes.Callvirt, set_y)
    e.br(OpCodes.Br, "RET")
    e.label("MOVE_X")
    e.op(OpCodes.Ldarg_0)
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Callvirt, get_x)
    e.op(OpCodes.Ldloc, loc_q); e.op(OpCodes.Ldfld, f_x)
    e.op(OpCodes.Ldloc, loc_b); e.op(OpCodes.Ldfld, f_x)
    e.op(OpCodes.Sub); e.op(OpCodes.Add); e.op(OpCodes.Callvirt, set_x)
    e.br(OpCodes.Br, "RET")
    e.label("FILL")
    e.op(OpCodes.Ldarg_0); e.op(OpCodes.Ldarg_1); e.op(OpCodes.Callvirt, dock_ref)
    e.label("RET"); e.op(OpCodes.Ret)

    ilp = body.GetILProcessor()
    for i in e.build():
        ilp.Append(i)
    return h, dock_ref


def patch_do_dock(asm, helper):
    mod = asm.MainModule
    arrange = [t for t in all_types(mod) if t.Name == "UIArrangeManager"][0]
    do_dock = [m for m in arrange.Methods if m.Name == "DoDock"][0]
    body = do_dock.Body
    MethodBodyRocks.SimplifyMacros(body)
    n = 0
    for ins in body.Instructions:
        o = ins.Operand
        if isinstance(o, MethodReference) and o.Name == "Dock":
            if str(o.DeclaringType.Name) == "GraphicsObject":
                ins.OpCode = OpCodes.Call
                ins.Operand = helper
                n += 1
    MethodBodyRocks.OptimizeMacros(body)
    if n != 1:
        raise SystemExit("DoDock 里 Dock 调用点数量异常: %d" % n)
    return n


def main(src, dst):
    asm = AssemblyDefinition.ReadAssembly(src)
    helper, dock_ref = add_helper(asm)
    n = patch_do_dock(asm, helper)
    asm.Write(dst)
    print("DoDock 改写 %d 处 Dock 调用 -> %s；输出: %s" % (n, HELPER, dst))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
