
import struct, hashlib, os
HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ORIG = os.path.join(HERE, 'GT', 'GTDesigner.exe.orig')
PATCHED = os.path.join(HERE, 'GT', 'GTDesigner.exe')

def load(p):
    d = open(p,'rb').read()
    e = struct.unpack_from('<I', d, 0x3c)[0]
    coff = e + 4
    nsec, = struct.unpack_from('<H', d, coff+2)
    optsz, = struct.unpack_from('<H', d, coff+16)
    opt = coff + 20
    magic, = struct.unpack_from('<H', d, opt)
    ep, = struct.unpack_from('<I', d, opt+16)
    ddoff = opt + (96 if magic == 0x10b else 112)
    imp_rva, imp_sz = struct.unpack_from('<II', d, ddoff + 1*8)
    cli = struct.unpack_from('<II', d, ddoff + 14*8)
    secoff = opt + optsz
    secs = []
    for i in range(nsec):
        o = secoff + i*40
        nm = d[o:o+8].rstrip(b'\0').decode()
        vsz, va, rsz, rptr = struct.unpack_from('<IIII', d, o+8)
        ch, = struct.unpack_from('<I', d, o+36)
        secs.append((nm, va, vsz, rptr, rsz, ch))
    return d, secs, ep, imp_rva, cli

def r2o(secs, rva):
    for nm, va, vsz, rptr, rsz, ch in secs:
        if va <= rva < va + max(vsz, rsz):
            return rptr + (rva - va)
    return None

def imports(d, secs, rva):
    names = []
    off = r2o(secs, rva)
    while True:
        desc = d[off:off+20]
        if desc == b'\0'*20: break
        name_rva, = struct.unpack_from('<I', desc, 12)
        no = r2o(secs, name_rva)
        end = d.index(b'\0', no)
        names.append(d[no:end].decode())
        off += 20
    return names

for label, p in (('orig', ORIG), ('patched', PATCHED)):
    d, secs, ep, imp_rva, cli = load(p)
    epo = r2o(secs, ep)
    print(label, 'size=%d' % len(d), 'ep_rva=%#x' % ep, 'ep_bytes=%s' % d[epo:epo+6].hex(),
          'cli=%s' % (cli,), 'imports=%s' % imports(d, secs, imp_rva))

a = load(ORIG); b = load(PATCHED)
assert [s[0] for s in a[1]] == [s[0] for s in b[1]], '节名/顺序变了'
assert [s[5] for s in a[1]] == [s[5] for s in b[1]], '节属性变了'
assert a[4] == b[4], 'CLI 头变了'
assert imports(a[0], a[1], a[3]) == imports(b[0], b[1], b[3]), '导入表变了'
print('[OK] 节名/顺序/属性一致，CLI 头一致，导入 DLL 一致 → 没有新增原生代码入口')
