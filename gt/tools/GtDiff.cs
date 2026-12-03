using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

public static class GtDiff
{
    static string Sig(Instruction ins)
    {
        var o = ins.Operand;
        string s;
        if (o == null) s = "";
        else if (o is MethodReference) { var m = (MethodReference)o; s = "M:" + (m.DeclaringType == null ? "?" : m.DeclaringType.Name) + "::" + m.Name; }
        else if (o is FieldReference) { var f = (FieldReference)o; s = "F:" + (f.DeclaringType == null ? "?" : f.DeclaringType.Name) + "::" + f.Name; }
        else if (o is Instruction) s = "->" + ((Instruction)o).Offset;
        else if (o is VariableDefinition) s = "V" + ((VariableDefinition)o).Index;
        else if (o is ParameterDefinition) s = "A:" + ((ParameterDefinition)o).Name;
        else if (o is string) s = "S:" + (string)o;
        else if (o is TypeReference) s = "T:" + ((TypeReference)o).FullName;
        else s = o.ToString();
        return ins.OpCode.Name + " " + s;
    }

    static IEnumerable<TypeDefinition> Walk(TypeDefinition t)
    {
        yield return t;
        foreach (var n in t.NestedTypes) foreach (var x in Walk(n)) yield return x;
    }

    static Dictionary<string, MethodDefinition> Index(AssemblyDefinition asm)
    {
        var d = new Dictionary<string, MethodDefinition>();
        foreach (var top in asm.MainModule.Types)
            foreach (var t in Walk(top))
                foreach (var m in t.Methods)
                    d[t.FullName + "::" + m.Name + "/" + m.Parameters.Count] = m;
        return d;
    }

    static List<string> Body(MethodDefinition m)
    {
        var l = new List<string>();
        if (!m.HasBody) return l;
        foreach (var ins in m.Body.Instructions) l.Add(Sig(ins));
        return l;
    }

    public static int Run(string a, string b)
    {
        var A = AssemblyDefinition.ReadAssembly(a);
        var B = AssemblyDefinition.ReadAssembly(b);
        var ia = Index(A); var ib = Index(B);
        var onlyA = new List<string>(); var onlyB = new List<string>();
        foreach (var k in ia.Keys) if (!ib.ContainsKey(k)) onlyA.Add(k);
        foreach (var k in ib.Keys) if (!ia.ContainsKey(k)) onlyB.Add(k);
        Console.WriteLine("methods: " + ia.Count + " -> " + ib.Count);
        Console.WriteLine("only-in-orig: " + (onlyA.Count == 0 ? "(none)" : string.Join(", ", onlyA)));
        Console.WriteLine("only-in-new : " + (onlyB.Count == 0 ? "(none)" : string.Join(", ", onlyB)));
        int diffs = 0;
        foreach (var k in ia.Keys)
        {
            if (!ib.ContainsKey(k)) continue;
            var la = Body(ia[k]); var lb = Body(ib[k]);
            if (la.Count == lb.Count) { bool same = true; for (int i = 0; i < la.Count; i++) if (la[i] != lb[i]) { same = false; break; } if (same) continue; }
            diffs++;
            Console.WriteLine("--- DIFF " + k + " (" + la.Count + " -> " + lb.Count + ")");
            int n = Math.Min(Math.Min(la.Count, lb.Count), 200);
            for (int i = 0; i < n; i++)
                if (la[i] != lb[i]) Console.WriteLine("   @" + i + " orig: " + la[i] + "\n        new : " + lb[i]);
        }
        Console.WriteLine("bodies differing: " + diffs);
        return 0;
    }
}

public static class DProgram
{
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        if (args.Length < 2) { Console.WriteLine("usage: gtdiff <a> <b>"); return 2; }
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
    static int RunInner(string[] args) { return GtDiff.Run(args[0], args[1]); }
}
