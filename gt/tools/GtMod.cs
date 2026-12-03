using System;
using System.Collections.Generic;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

public static class GtMod
{
    sealed class Item { public int Kind; public OpCode Op; public object Operand; public string Label; }

    sealed class Emitter
    {
        readonly List<Item> items = new List<Item>();
        public void Op(OpCode op) { items.Add(new Item { Kind = 0, Op = op }); }
        public void Op(OpCode op, object operand) { items.Add(new Item { Kind = 0, Op = op, Operand = operand }); }
        public void Label(string n) { items.Add(new Item { Kind = 1, Label = n }); }
        public void Br(OpCode op, string target) { items.Add(new Item { Kind = 2, Op = op, Label = target }); }
        public void Br(OpCode op, Instruction target) { items.Add(new Item { Kind = 2, Op = op, Operand = target }); }

        public List<Instruction> Build()
        {
            var marks = new Dictionary<string, Instruction>();
            foreach (var it in items) if (it.Kind == 1) marks[it.Label] = Instruction.Create(OpCodes.Nop);
            var body = new List<Instruction>();
            foreach (var it in items)
            {
                if (it.Kind == 1) { body.Add(marks[it.Label]); continue; }
                if (it.Kind == 0) { body.Add(it.Operand == null ? Instruction.Create(it.Op) : Make(it.Op, it.Operand)); continue; }
                Instruction tgt = it.Operand as Instruction;
                if (tgt == null) tgt = marks[it.Label];
                body.Add(Instruction.Create(it.Op, tgt));
            }
            return body;
        }

        static Instruction Make(OpCode op, object o)
        {
            if (o is ParameterDefinition) return Instruction.Create(op, (ParameterDefinition)o);
            if (o is VariableDefinition) return Instruction.Create(op, (VariableDefinition)o);
            if (o is MethodReference) return Instruction.Create(op, (MethodReference)o);
            if (o is FieldReference) return Instruction.Create(op, (FieldReference)o);
            if (o is TypeReference) return Instruction.Create(op, (TypeReference)o);
            if (o is int) return Instruction.Create(op, (int)o);
            if (o is sbyte) return Instruction.Create(op, (sbyte)o);
            if (o is float) return Instruction.Create(op, (float)o);
            if (o is double) return Instruction.Create(op, (double)o);
            if (o is string) return Instruction.Create(op, (string)o);
            throw new ArgumentException("unsupported operand: " + o);
        }
    }

    static IEnumerable<TypeDefinition> Walk(TypeDefinition t)
    {
        yield return t;
        foreach (var n in t.NestedTypes) foreach (var x in Walk(n)) yield return x;
    }

    static List<TypeDefinition> AllTypes(ModuleDefinition mod)
    {
        var outl = new List<TypeDefinition>();
        foreach (var t in mod.Types) outl.AddRange(Walk(t));
        return outl;
    }

    static Dictionary<string, MemberReference> CollectRefs(ModuleDefinition mod)
    {
        var refs = new Dictionary<string, MemberReference>();
        foreach (var t in AllTypes(mod))
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue;
                foreach (var ins in m.Body.Instructions)
                {
                    var o = ins.Operand as MemberReference;
                    if (o == null || o.DeclaringType == null) continue;
                    if (!(o is MethodReference) && !(o is FieldReference)) continue;
                    var key = o.DeclaringType.Name + "::" + o.Name;
                    if (!refs.ContainsKey(key)) refs[key] = o;
                }
            }
        return refs;
    }

    static MethodReference Ref(Dictionary<string, MemberReference> refs, string key)
    {
        MemberReference r;
        if (!refs.TryGetValue(key, out r)) throw new Exception(": " + key);
        return (MethodReference)r;
    }

    static FieldReference FldRef(Dictionary<string, MemberReference> refs, string key)
    {
        MemberReference r;
        if (!refs.TryGetValue(key, out r)) throw new Exception(": " + key);
        return (FieldReference)r;
    }

    static TypeDefinition Arrange(ModuleDefinition mod)
    {
        foreach (var t in AllTypes(mod)) if (t.Name == "UIArrangeManager") return t;
        throw new Exception(" UIArrangeManager");
    }

    static MethodDefinition Method(TypeDefinition t, string name)
    {
        foreach (var m in t.Methods) if (m.Name == name) return m;
        throw new Exception(" " + name);
    }

    static MethodReference RoundRef(ModuleDefinition mod)
    {
        var mathT = new TypeReference("System", "Math", mod, mod.TypeSystem.CoreLibrary);
        var mr = new MethodReference("Round", mod.TypeSystem.Double, mathT);
        mr.Parameters.Add(new ParameterDefinition(mod.TypeSystem.Double));
        return mr;
    }

    // ----------  ----------
    static MethodDefinition AddAlignHelpers(ModuleDefinition mod, Dictionary<string, MemberReference> refs)
    {
        var single = mod.TypeSystem.Single;
        var int32 = mod.TypeSystem.Int32;
        var voidT = mod.TypeSystem.Void;
        var singleRef = new ByReferenceType(single);

        var getExtent = Ref(refs, "GraphicsObject::GetExtent");
        var goT = getExtent.DeclaringType;
        var rectT = getExtent.ReturnType;
        var getX = Ref(refs, "GraphicsObject::get_X");
        var setX = Ref(refs, "GraphicsObject::set_X");
        var getY = Ref(refs, "GraphicsObject::get_Y");
        var setY = Ref(refs, "GraphicsObject::set_Y");
        var getTransformed = new MethodReference("GetTransformedBounds", rectT, goT) { HasThis = true };

        var arrange = Arrange(mod);
        var doAlign = Method(arrange, "DoAlign");
        var alignT = doAlign.Parameters[0].ParameterType;

        var fX = new FieldReference("X", single, rectT);
        var fY = new FieldReference("Y", single, rectT);
        var fW = new FieldReference("Width", single, rectT);
        var fH = new FieldReference("Height", single, rectT);

        Func<string, TypeReference, List<KeyValuePair<string, TypeReference>>, MethodDefinition> newMethod =
            (name, ret, ps) =>
            {
                var h = new MethodDefinition(name, Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static | Mono.Cecil.MethodAttributes.HideBySig, ret);
                foreach (var kv in ps)
                {
                    var p = new ParameterDefinition(kv.Value);
                    p.Name = kv.Key;
                    h.Parameters.Add(p);
                }
                arrange.Methods.Add(h);
                h.Body.InitLocals = true;
                h.Body.MaxStackSize = 8;
                return h;
            };

        var dParams = new List<KeyValuePair<string, TypeReference>>();
        dParams.Add(new KeyValuePair<string, TypeReference>("mode", int32));
        foreach (var n in new string[] { "rx", "ry", "rw", "rh", "bx", "by", "bw", "bh" })
            dParams.Add(new KeyValuePair<string, TypeReference>(n, single));
        dParams.Add(new KeyValuePair<string, TypeReference>("dx", singleRef));
        dParams.Add(new KeyValuePair<string, TypeReference>("dy", singleRef));

        var delta = newMethod("GtAlignDelta", voidT, dParams);
        var a = delta.Parameters;
        var round = RoundRef(mod);

        var e = new Emitter();
        Action<int> outAddr = i => e.Op(OpCodes.Ldarg, a[i]);
        Action<int> fld = i => e.Op(OpCodes.Ldarg, a[i]);
        Action<int, int> halfTop = (hi, lo) =>
        {
            e.Op(OpCodes.Ldarg, a[hi - 2]);
            e.Op(OpCodes.Ldarg, a[hi]); e.Op(OpCodes.Ldarg, a[lo]);
            e.Op(OpCodes.Sub);
            e.Op(OpCodes.Conv_R8); e.Op(OpCodes.Ldc_R8, 2.0); e.Op(OpCodes.Div);
            e.Op(OpCodes.Call, round);
            e.Op(OpCodes.Conv_R4);
            e.Op(OpCodes.Add);
        };

        outAddr(9); e.Op(OpCodes.Ldc_R4, 0f); e.Op(OpCodes.Stind_R4);
        outAddr(10); e.Op(OpCodes.Ldc_R4, 0f); e.Op(OpCodes.Stind_R4);
        for (int k = 0; k < 6; k++)
        {
            e.Op(OpCodes.Ldarg, a[0]);
            e.Op(OpCodes.Ldc_I4, k + 1);
            e.Br(OpCodes.Beq, "L" + k);
        }
        e.Br(OpCodes.Br, "LDONE");
        e.Label("L0");
        outAddr(9); fld(1); fld(5); e.Op(OpCodes.Sub); e.Op(OpCodes.Stind_R4);
        e.Br(OpCodes.Br, "LDONE");
        e.Label("L1");
        outAddr(9); halfTop(3, 7); fld(5); e.Op(OpCodes.Sub); e.Op(OpCodes.Stind_R4);
        e.Br(OpCodes.Br, "LDONE");
        e.Label("L2");
        outAddr(9);
        fld(1); fld(3); e.Op(OpCodes.Add);
        fld(5); fld(7); e.Op(OpCodes.Add);
        e.Op(OpCodes.Sub); e.Op(OpCodes.Stind_R4);
        e.Br(OpCodes.Br, "LDONE");
        e.Label("L3");
        outAddr(10); fld(2); fld(6); e.Op(OpCodes.Sub); e.Op(OpCodes.Stind_R4);
        e.Br(OpCodes.Br, "LDONE");
        e.Label("L4");
        outAddr(10); halfTop(4, 8); fld(6); e.Op(OpCodes.Sub); e.Op(OpCodes.Stind_R4);
        e.Br(OpCodes.Br, "LDONE");
        e.Label("L5");
        outAddr(10);
        fld(2); fld(4); e.Op(OpCodes.Add);
        fld(6); fld(8); e.Op(OpCodes.Add);
        e.Op(OpCodes.Sub); e.Op(OpCodes.Stind_R4);
        e.Label("LDONE");
        e.Op(OpCodes.Ret);

        var ilp = delta.Body.GetILProcessor();
        foreach (var i in e.Build()) ilp.Append(i);

        var selfParams = new List<KeyValuePair<string, TypeReference>>();
        selfParams.Add(new KeyValuePair<string, TypeReference>("objs", getExtent.Parameters[0].ParameterType));
        selfParams.Add(new KeyValuePair<string, TypeReference>("mode", alignT));
        var self = newMethod("GtAlignSelf", voidT, selfParams);

        var iLoc = new VariableDefinition(int32);
        var union = new VariableDefinition(rectT);
        var objLoc = new VariableDefinition(goT);
        var bLoc = new VariableDefinition(rectT);
        var dxLoc = new VariableDefinition(single);
        var dyLoc = new VariableDefinition(single);
        foreach (var v in new VariableDefinition[] { iLoc, union, objLoc, bLoc, dxLoc, dyLoc })
            self.Body.Variables.Add(v);

        e = new Emitter();
        e.Op(OpCodes.Ldarg_0);
        e.Br(OpCodes.Brfalse, "RET");
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Ldlen); e.Op(OpCodes.Conv_I4);
        e.Br(OpCodes.Brfalse, "RET");
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Ldc_I4_1); e.Op(OpCodes.Call, getExtent);
        e.Op(OpCodes.Stloc, union);
        e.Op(OpCodes.Ldc_I4_0); e.Op(OpCodes.Stloc, iLoc);
        e.Label("LOOP");
        e.Op(OpCodes.Ldloc, iLoc);
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Ldlen); e.Op(OpCodes.Conv_I4);
        e.Br(OpCodes.Bge, "END");
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Ldloc, iLoc); e.Op(OpCodes.Ldelem_Ref);
        e.Op(OpCodes.Stloc, objLoc);
        e.Op(OpCodes.Ldloc, objLoc); e.Op(OpCodes.Callvirt, getTransformed);
        e.Op(OpCodes.Stloc, bLoc);
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Conv_I4);
        e.Op(OpCodes.Ldloc, union); e.Op(OpCodes.Ldfld, fX);
        e.Op(OpCodes.Ldloc, union); e.Op(OpCodes.Ldfld, fY);
        e.Op(OpCodes.Ldloc, union); e.Op(OpCodes.Ldfld, fW);
        e.Op(OpCodes.Ldloc, union); e.Op(OpCodes.Ldfld, fH);
        e.Op(OpCodes.Ldloc, bLoc); e.Op(OpCodes.Ldfld, fX);
        e.Op(OpCodes.Ldloc, bLoc); e.Op(OpCodes.Ldfld, fY);
        e.Op(OpCodes.Ldloc, bLoc); e.Op(OpCodes.Ldfld, fW);
        e.Op(OpCodes.Ldloc, bLoc); e.Op(OpCodes.Ldfld, fH);
        e.Op(OpCodes.Ldloca, dxLoc); e.Op(OpCodes.Ldloca, dyLoc);
        e.Op(OpCodes.Call, delta);
        e.Op(OpCodes.Ldloc, objLoc);
        e.Op(OpCodes.Ldloc, objLoc); e.Op(OpCodes.Callvirt, getX);
        e.Op(OpCodes.Ldloc, dxLoc); e.Op(OpCodes.Add);
        e.Op(OpCodes.Callvirt, setX);
        e.Op(OpCodes.Ldloc, objLoc);
        e.Op(OpCodes.Ldloc, objLoc); e.Op(OpCodes.Callvirt, getY);
        e.Op(OpCodes.Ldloc, dyLoc); e.Op(OpCodes.Add);
        e.Op(OpCodes.Callvirt, setY);
        e.Op(OpCodes.Ldloc, iLoc); e.Op(OpCodes.Ldc_I4_1); e.Op(OpCodes.Add);
        e.Op(OpCodes.Stloc, iLoc);
        e.Br(OpCodes.Br, "LOOP");
        e.Label("END");
        e.Label("RET");
        e.Op(OpCodes.Ret);

        ilp = self.Body.GetILProcessor();
        foreach (var i in e.Build()) ilp.Append(i);
        return self;
    }

    static int PatchDoAlign(ModuleDefinition mod, MethodDefinition helper)
    {
        var doAlign = Method(Arrange(mod), "DoAlign");
        var body = doAlign.Body;
        MethodBodyRocks.SimplifyMacros(body);
        var ins = new List<Instruction>(body.Instructions);
        int addUndoAt = -1;
        for (int i = 0; i < ins.Count; i++)
        {
            var mr = ins[i].Operand as MethodReference;
            if (mr != null && mr.Name == "AddUndo") { addUndoAt = i; break; }
        }
        if (addUndoAt < 0) throw new Exception("DoAlign  AddUndo");
        var anchor = ins[addUndoAt + 1];

        FieldReference mObjects = null;
        Instruction doneTarget = null;
        for (int i = addUndoAt + 1; i < ins.Count; i++)
        {
            var x = ins[i];
            var fr = x.Operand as FieldReference;
            if (mObjects == null && fr != null && fr.Name == "m_Objects") mObjects = fr;
            var mr = x.Operand as MethodReference;
            if (mr != null && mr.Name == "DoSelectedObjectsChanged")
            {
                doneTarget = ins[i - 2];
                if (!doneTarget.OpCode.Name.StartsWith("ldarg"))
                    throw new Exception("DoSelectedObjectsChanged  ldarg");
                break;
            }
        }
        if (mObjects == null || doneTarget == null) throw new Exception("DoAlign  m_Objects / DoSelectedObjectsChanged");

        var e = new Emitter();
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Ldfld, mObjects);
        e.Op(OpCodes.Ldlen); e.Op(OpCodes.Conv_I4); e.Op(OpCodes.Ldc_I4_2);
        e.Br(OpCodes.Blt, anchor);
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Ldfld, mObjects);
        e.Op(OpCodes.Ldarg_1);
        e.Op(OpCodes.Call, helper);
        e.Br(OpCodes.Br, doneTarget);
        var newIns = e.Build();
        var ilp = body.GetILProcessor();
        foreach (var x in newIns) ilp.InsertBefore(anchor, x);
        MethodBodyRocks.OptimizeMacros(body);
        return newIns.Count;
    }

    // ----------  ----------
    static MethodDefinition AddDockHelper(ModuleDefinition mod, Dictionary<string, MemberReference> refs)
    {
        var single = mod.TypeSystem.Single;
        var int32 = mod.TypeSystem.Int32;
        var voidT = mod.TypeSystem.Void;

        var getExtent = Ref(refs, "GraphicsObject::GetExtent");
        var rectT = getExtent.ReturnType;
        var goT = getExtent.DeclaringType;
        var getTransformed = new MethodReference("GetTransformedBounds", rectT, goT) { HasThis = true };
        var getLocked = Ref(refs, "GraphicsObject::get_Locked");
        var getOwner = Ref(refs, "GraphicsObject::get_OwnerComposition");
        var dockRef = Ref(refs, "GraphicsObject::Dock");
        var alignRef = Ref(refs, "GraphicsCompositionRenderBase::Align");
        var compT = alignRef.DeclaringType;
        var getX = Ref(refs, "GraphicsObject::get_X");
        var setX = Ref(refs, "GraphicsObject::set_X");
        var getY = Ref(refs, "GraphicsObject::get_Y");
        var setY = Ref(refs, "GraphicsObject::set_Y");
        var fX = new FieldReference("X", single, rectT);
        var fY = new FieldReference("Y", single, rectT);

        var arrange = Arrange(mod);
        var h = new MethodDefinition("GtDockPos", Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static | Mono.Cecil.MethodAttributes.HideBySig, voidT);
        var p0 = new ParameterDefinition(goT); p0.Name = "o"; h.Parameters.Add(p0);
        var p1 = new ParameterDefinition(dockRef.Parameters[0].ParameterType); p1.Name = "t"; h.Parameters.Add(p1);
        arrange.Methods.Add(h);

        var body = h.Body;
        body.InitLocals = true;
        body.MaxStackSize = 8;
        var locB = new VariableDefinition(rectT);
        var locQ = new VariableDefinition(rectT);
        var locComp = new VariableDefinition(compT);
        var locMode = new VariableDefinition(int32);
        foreach (var v in new VariableDefinition[] { locB, locQ, locComp, locMode }) body.Variables.Add(v);

        var e = new Emitter();
        e.Op(OpCodes.Ldarg_0); e.Br(OpCodes.Brfalse, "RET");
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Callvirt, getLocked); e.Br(OpCodes.Brtrue, "RET");
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Ldc_I4_1); e.Br(OpCodes.Beq, "FILL");
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Callvirt, getTransformed); e.Op(OpCodes.Stloc, locB);
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Callvirt, getOwner);
        e.Op(OpCodes.Castclass, compT); e.Op(OpCodes.Stloc, locComp);
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Ldc_I4_3); e.Br(OpCodes.Beq, "MODE_L");
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Ldc_I4_4); e.Br(OpCodes.Beq, "MODE_R");
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Ldc_I4, 2); e.Br(OpCodes.Beq, "MODE_T");
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Ldc_I4, 5); e.Br(OpCodes.Beq, "MODE_B");
        e.Br(OpCodes.Br, "FILL");
        e.Label("MODE_L"); e.Op(OpCodes.Ldc_I4_1); e.Br(OpCodes.Br, "MODE_GO");
        e.Label("MODE_R"); e.Op(OpCodes.Ldc_I4_3); e.Br(OpCodes.Br, "MODE_GO");
        e.Label("MODE_T"); e.Op(OpCodes.Ldc_I4_4); e.Br(OpCodes.Br, "MODE_GO");
        e.Label("MODE_B"); e.Op(OpCodes.Ldc_I4, 6);
        e.Label("MODE_GO"); e.Op(OpCodes.Stloc, locMode);
        e.Op(OpCodes.Ldloc, locComp); e.Op(OpCodes.Ldloc, locMode); e.Op(OpCodes.Ldloc, locB);
        e.Op(OpCodes.Callvirt, alignRef); e.Op(OpCodes.Stloc, locQ);
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Ldc_I4_3); e.Br(OpCodes.Beq, "MOVE_X");
        e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Ldc_I4_4); e.Br(OpCodes.Beq, "MOVE_X");
        e.Op(OpCodes.Ldarg_0);
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Callvirt, getY);
        e.Op(OpCodes.Ldloc, locQ); e.Op(OpCodes.Ldfld, fY);
        e.Op(OpCodes.Ldloc, locB); e.Op(OpCodes.Ldfld, fY);
        e.Op(OpCodes.Sub); e.Op(OpCodes.Add); e.Op(OpCodes.Callvirt, setY);
        e.Br(OpCodes.Br, "RET");
        e.Label("MOVE_X");
        e.Op(OpCodes.Ldarg_0);
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Callvirt, getX);
        e.Op(OpCodes.Ldloc, locQ); e.Op(OpCodes.Ldfld, fX);
        e.Op(OpCodes.Ldloc, locB); e.Op(OpCodes.Ldfld, fX);
        e.Op(OpCodes.Sub); e.Op(OpCodes.Add); e.Op(OpCodes.Callvirt, setX);
        e.Br(OpCodes.Br, "RET");
        e.Label("FILL");
        e.Op(OpCodes.Ldarg_0); e.Op(OpCodes.Ldarg_1); e.Op(OpCodes.Callvirt, dockRef);
        e.Label("RET"); e.Op(OpCodes.Ret);

        var ilp = body.GetILProcessor();
        foreach (var i in e.Build()) ilp.Append(i);
        return h;
    }

    static int PatchDoDock(ModuleDefinition mod, MethodDefinition helper)
    {
        var doDock = Method(Arrange(mod), "DoDock");
        var body = doDock.Body;
        MethodBodyRocks.SimplifyMacros(body);
        int n = 0;
        foreach (var ins in body.Instructions)
        {
            var mr = ins.Operand as MethodReference;
            if (mr != null && mr.Name == "Dock" && mr.DeclaringType.Name == "GraphicsObject")
            {
                ins.OpCode = OpCodes.Call;
                ins.Operand = helper;
                n++;
            }
        }
        MethodBodyRocks.OptimizeMacros(body);
        if (n != 1) throw new Exception("DoDock  Dock : " + n);
        return n;
    }

    public static string Run(string src, string dst)
    {
        var asm = AssemblyDefinition.ReadAssembly(src);
        var mod = asm.MainModule;
        var refs = CollectRefs(mod);
        var selfHelper = AddAlignHelpers(mod, refs);
        int nAlign = PatchDoAlign(mod, selfHelper);
        var dockHelper = AddDockHelper(mod, refs);
        int nDock = PatchDoDock(mod, dockHelper);
        asm.Write(dst);
        asm.Dispose();
        return "DoAlign  " + nAlign + " DoDock  " + nDock + "  Dock  -> GtDockPos GtAlignSelf / GtAlignDelta / GtDockPos";
    }
}

public static class Program
{
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        if (args.Length < 2) { Console.WriteLine("usage: gtmod <src.exe> <dst.exe>"); return 2; }
        return RunInner(args);
    }

    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        var n = new AssemblyName(e.Name).Name;
        var p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, n + ".dll");
        if (File.Exists(p)) return Assembly.Load(File.ReadAllBytes(p));
        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunInner(string[] args)
    {
        try { Console.WriteLine(GtMod.Run(args[0], args[1])); return 0; }
        catch (Exception ex) { Console.WriteLine("FAIL: " + ex); return 1; }
    }
}
