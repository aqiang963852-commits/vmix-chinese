using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

public static class JitCheck
{
    static Assembly Resolve(object sender, ResolveEventArgs e)
    {
        var n = new AssemblyName(e.Name).Name;
        var p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, n + ".dll");
        if (File.Exists(p)) return Assembly.Load(File.ReadAllBytes(p));
        return null;
    }

    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        return RunInner(args);
    }

    static int MathTests(Type t)
    {
        var m = t.GetMethod("GtAlignDelta", BindingFlags.NonPublic | BindingFlags.Static);
        int bad = 0;
        // union rect (rx,ry,rw,rh) = (10,20,100,50); object box (bx,by,bw,bh) = (50,80,60,30)
        var cases = new object[][] {
            new object[] { 1, 10f,20f,100f,50f, 50f,80f,60f,30f, -40f, 0f },   // Left
            new object[] { 2, 10f,20f,100f,50f, 50f,80f,60f,30f, -20f, 0f },   // Center
            new object[] { 3, 10f,20f,100f,50f, 50f,80f,60f,30f,   0f, 0f },   // Right
            new object[] { 4, 10f,20f,100f,50f, 50f,80f,60f,30f,   0f, -60f }, // Top
            new object[] { 5, 10f,20f,100f,50f, 50f,80f,60f,30f,   0f, -50f }, // Middle
            new object[] { 6, 10f,20f,100f,50f, 50f,80f,60f,30f,   0f, -40f }, // Bottom
        };
        foreach (var c in cases)
        {
            var args = new object[] { c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7], c[8], 0f, 0f };
            m.Invoke(null, args);
            float dx = (float)args[9], dy = (float)args[10];
            float ex = (float)c[9], ey = (float)c[10];
            bool ok = Math.Abs(dx - ex) < 0.001f && Math.Abs(dy - ey) < 0.001f;
            if (!ok) bad++;
            Console.WriteLine((ok ? "MATH OK   " : "MATH FAIL ") + "mode=" + c[0] + " dx=" + dx + " (exp " + ex + ") dy=" + dy + " (exp " + ey + ")");
        }
        Console.WriteLine(bad == 0 ? "ALL MATH OK" : "MATH FAILURES: " + bad);
        return bad;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RunInner(string[] args)
    {
        var asm = Assembly.Load(File.ReadAllBytes(args[0]));
        var t = asm.GetType("GTDesigner.UIArrangeManager", true);
        Console.WriteLine("type ok: " + t.FullName);
        int bad = 0;
        foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance))
        {
            if (m.Name != "DoAlign" && m.Name != "DoDock" && m.Name != "GtAlignDelta" && m.Name != "GtAlignSelf" && m.Name != "GtDockPos") continue;
            try
            {
                RuntimeHelpers.PrepareMethod(m.MethodHandle);
                Console.WriteLine("JIT OK   " + m.Name + " (" + m.GetParameters().Length + " params)");
            }
            catch (Exception ex)
            {
                bad++;
                Console.WriteLine("JIT FAIL " + m.Name + ": " + ex.GetType().Name + " " + ex.Message);
            }
        }
        Console.WriteLine(bad == 0 ? "ALL JIT OK" : "FAILURES: " + bad);
        int mathBad = MathTests(t);
        return (bad == 0 && mathBad == 0) ? 0 : 1;
    }
}
