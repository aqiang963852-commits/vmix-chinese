# -*- coding: utf-8 -*-
"""加载 Mono.Cecil。

默认走 clr.AddReference（LoadFrom）。有些机器上 .NET 会以「从网络位置加载」为由
拒绝（HRESULT 0x80131515），那就改成从内存加载字节 —— 内容一样，只是绕开那条策略。
"""
import os

CECIL = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'lib', 'Mono.Cecil.dll')


def load(clr, path=None):
    path = path or CECIL
    rocks = os.path.join(os.path.dirname(path), 'Mono.Cecil.Rocks.dll')
    for p in (path, rocks):
        if not os.path.exists(p):
            continue
        try:
            clr.AddReference(p)
        except Exception:
            from System.IO import File
            from System.Reflection import Assembly
            Assembly.Load(File.ReadAllBytes(p))
