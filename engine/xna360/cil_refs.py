"""Lists what a .NET assembly uses from other assemblies: every referenced type and member, with its signature and how
many times the game's IL uses it. Pure ECMA-335 reading, no .NET needed.

Usage: python -I cil_refs.py <assembly.dll> [--json out.json] [--fna-src <FNA/src>] [--md out.md]

With --fna-src, each XNA type and member is checked by name against FNA's source (a text search, so a found name can
still differ in its overloads: the report keeps the signatures for that check).
"""
import argparse
import collections
import json
import os
import re
import struct
import sys

CODED = {
    'TypeDefOrRef': (2, [0x02, 0x01, 0x1B]),
    'HasConstant': (2, [0x04, 0x08, 0x17]),
    'HasCustomAttribute': (5, [0x06, 0x04, 0x01, 0x02, 0x08, 0x09, 0x0A, 0x00, 0x0E, 0x17, 0x14, 0x11, 0x1A, 0x1B,
                               0x20, 0x23, 0x26, 0x27, 0x28, 0x2A, 0x2C, 0x2B]),
    'HasFieldMarshal': (1, [0x04, 0x08]),
    'HasDeclSecurity': (2, [0x02, 0x06, 0x20]),
    'MemberRefParent': (3, [0x02, 0x01, 0x1A, 0x06, 0x1B]),
    'HasSemantics': (1, [0x14, 0x17]),
    'MethodDefOrRef': (1, [0x06, 0x0A]),
    'MemberForwarded': (1, [0x04, 0x06]),
    'Implementation': (2, [0x26, 0x23, 0x27]),
    'CustomAttributeType': (3, [None, None, 0x06, 0x0A, None]),
    'ResolutionScope': (2, [0x00, 0x1A, 0x23, 0x01]),
    'TypeOrMethodDef': (1, [0x02, 0x06]),
}
SCHEMA = {
    0x00: ['u2', 'S', 'G', 'G', 'G'], 0x01: ['c:ResolutionScope', 'S', 'S'],
    0x02: ['u4', 'S', 'S', 'c:TypeDefOrRef', 't:04', 't:06'], 0x03: ['t:04'], 0x04: ['u2', 'S', 'B'],
    0x05: ['t:06'], 0x06: ['u4', 'u2', 'u2', 'S', 'B', 't:08'], 0x07: ['t:08'], 0x08: ['u2', 'u2', 'S'],
    0x09: ['t:02', 'c:TypeDefOrRef'], 0x0A: ['c:MemberRefParent', 'S', 'B'], 0x0B: ['u2', 'c:HasConstant', 'B'],
    0x0C: ['c:HasCustomAttribute', 'c:CustomAttributeType', 'B'], 0x0D: ['c:HasFieldMarshal', 'B'],
    0x0E: ['u2', 'c:HasDeclSecurity', 'B'], 0x0F: ['u2', 'u4', 't:02'], 0x10: ['u4', 't:04'], 0x11: ['B'],
    0x12: ['t:02', 't:14'], 0x13: ['t:14'], 0x14: ['u2', 'S', 'c:TypeDefOrRef'], 0x15: ['t:02', 't:17'],
    0x16: ['t:17'], 0x17: ['u2', 'S', 'B'], 0x18: ['u2', 't:06', 'c:HasSemantics'],
    0x19: ['t:02', 'c:MethodDefOrRef', 'c:MethodDefOrRef'], 0x1A: ['S'], 0x1B: ['B'],
    0x1C: ['u2', 'c:MemberForwarded', 'S', 't:1A'], 0x1D: ['u4', 't:04'], 0x1E: ['u4', 'u4'], 0x1F: ['u4'],
    0x20: ['u4', 'u2', 'u2', 'u2', 'u2', 'u4', 'B', 'S', 'S'], 0x21: ['u4'], 0x22: ['u4', 'u4', 'u4'],
    0x23: ['u2', 'u2', 'u2', 'u2', 'u4', 'B', 'S', 'S', 'B'], 0x24: ['u4', 't:23'], 0x25: ['u4', 'u4', 'u4', 't:23'],
    0x26: ['u4', 'S', 'B'], 0x27: ['u4', 'u4', 'S', 'S', 'c:Implementation'],
    0x28: ['u4', 'u4', 'S', 'c:Implementation'], 0x29: ['t:02', 't:02'], 0x2A: ['u2', 'u2', 'c:TypeOrMethodDef', 'S'],
    0x2B: ['c:MethodDefOrRef', 'B'], 0x2C: ['t:2A', 'c:TypeDefOrRef'],
}
# operand sizes of one-byte opcodes (default 0); 'S' = switch
OP1 = {}
for o in range(0x0E, 0x14): OP1[o] = 1
OP1.update({0x1F: 1, 0x20: 4, 0x21: 8, 0x22: 4, 0x23: 8, 0x27: 4, 0x28: 4, 0x29: 4, 0x45: 'S', 0xDD: 4, 0xDE: 1})
for o in range(0x2B, 0x38): OP1[o] = 1
for o in range(0x38, 0x45): OP1[o] = 4
for o in [0x6F, 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x79, 0x7B, 0x7C, 0x7D, 0x7E, 0x7F, 0x80, 0x81, 0x8C, 0x8D, 0x8F,
          0xA3, 0xA4, 0xA5, 0xC2, 0xC6, 0xD0]:
    OP1[o] = 4
OP2 = {0x06: 4, 0x07: 4, 0x09: 2, 0x0A: 2, 0x0B: 2, 0x0C: 2, 0x0D: 2, 0x0E: 2, 0x12: 1, 0x15: 4, 0x16: 4, 0x19: 1,
       0x1C: 4}
ELEM = {0x01: 'void', 0x02: 'bool', 0x03: 'char', 0x04: 'sbyte', 0x05: 'byte', 0x06: 'short', 0x07: 'ushort',
        0x08: 'int', 0x09: 'uint', 0x0A: 'long', 0x0B: 'ulong', 0x0C: 'float', 0x0D: 'double', 0x0E: 'string',
        0x18: 'IntPtr', 0x19: 'UIntPtr', 0x1C: 'object', 0x16: 'TypedReference'}


class Assembly:
    def __init__(self, path):
        self.d = d = open(path, 'rb').read()
        pe = struct.unpack_from('<I', d, 0x3C)[0]
        nsec = struct.unpack_from('<H', d, pe + 6)[0]
        opt_size = struct.unpack_from('<H', d, pe + 20)[0]
        opt = pe + 24
        magic = struct.unpack_from('<H', d, opt)[0]
        dd = opt + (96 if magic == 0x10B else 112)
        self.sections = []
        sh = opt + opt_size
        for i in range(nsec):
            _, vsize, va, rsize, raw = struct.unpack_from('<8sIIII', d, sh + i * 40)
            self.sections.append((va, max(vsize, rsize), raw))
        cli_rva = struct.unpack_from('<I', d, dd + 14 * 8)[0]
        cli = self.off(cli_rva)
        md_rva, md_size, self.cli_flags = struct.unpack_from('<III', d, cli + 8)
        md = self.off(md_rva)
        assert d[md:md + 4] == b'BSJB'
        vlen = struct.unpack_from('<I', d, md + 12)[0]
        p = md + 16 + vlen + 2
        nstreams = struct.unpack_from('<H', d, p)[0]
        p += 2
        self.streams = {}
        for _ in range(nstreams):
            off, size = struct.unpack_from('<II', d, p)
            p += 8
            e = d.index(b'\0', p)
            name = d[p:e].decode()
            p = (e + 4) & ~3
            self.streams[name] = (md + off, size)
        self.read_tables()

    def off(self, rva):
        for va, size, raw in self.sections:
            if va <= rva < va + size:
                return rva - va + raw
        raise ValueError(hex(rva))

    def read_tables(self):
        d = self.d
        t = self.streams.get('#~', self.streams.get('#-'))[0]
        heap = d[t + 6]
        self.wide = {'S': 4 if heap & 1 else 2, 'G': 4 if heap & 2 else 2, 'B': 4 if heap & 4 else 2}
        valid = struct.unpack_from('<Q', d, t + 8)[0]
        p = t + 24
        self.rows = {}
        for i in range(64):
            if valid >> i & 1:
                self.rows[i] = struct.unpack_from('<I', d, p)[0]
                p += 4
        self.tables = {}
        for tid in sorted(self.rows):
            cols = SCHEMA[tid]
            sizes = [self.col_size(c) for c in cols]
            rowsize = sum(sizes)
            out = []
            for r in range(self.rows[tid]):
                row = []
                q = p + r * rowsize
                for c, s in zip(cols, sizes):
                    v = struct.unpack_from('<H' if s == 2 else '<I', d, q)[0]
                    q += s
                    row.append(v)
                out.append(row)
            self.tables[tid] = out
            p += rowsize * self.rows[tid]

    def col_size(self, c):
        if c == 'u2':
            return 2
        if c == 'u4':
            return 4
        if c in ('S', 'G', 'B'):
            return self.wide[c]
        if c.startswith('t:'):
            return 2 if self.rows.get(int(c[2:], 16), 0) < 0x10000 else 4
        bits, tabs = CODED[c[2:]]
        mx = max(self.rows.get(x, 0) for x in tabs if x is not None)
        return 2 if mx < (1 << (16 - bits)) else 4

    def string(self, i):
        s = self.streams['#Strings'][0] + i
        return self.d[s:self.d.index(b'\0', s)].decode('utf-8')

    def blob(self, i):
        p = self.streams['#Blob'][0] + i
        n, p = self.cint(p)
        return self.d[p:p + n]

    def cint(self, p, buf=None):
        b = buf if buf is not None else self.d
        x = b[p]
        if x & 0x80 == 0:
            return x, p + 1
        if x & 0xC0 == 0x80:
            return ((x & 0x3F) << 8) | b[p + 1], p + 2
        return ((x & 0x1F) << 24) | (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3], p + 4

    def coded(self, kind, v):
        bits, tabs = CODED[kind]
        return tabs[v & ((1 << bits) - 1)], (v >> bits) - 1

    # names
    def typeref_name(self, i):
        scope, name, ns = self.tables[0x01][i]
        name, ns = self.string(name), self.string(ns)
        st, si = self.coded('ResolutionScope', scope)
        full = f'{ns}.{name}' if ns else name
        if st == 0x01:
            outer_asm, outer = self.typeref_name(si)
            return outer_asm, f'{outer}+{name}'
        if st == 0x23:
            return self.string(self.tables[0x23][si][6]), full
        return '(this)', full

    def typedef_name(self, i):
        _, name, ns, *_ = self.tables[0x02][i]
        name, ns = self.string(name), self.string(ns)
        return f'{ns}.{name}' if ns else name

    def type_name(self, tab, idx):
        if tab == 0x01:
            return self.typeref_name(idx)
        if tab == 0x02:
            return '(this)', self.typedef_name(idx)
        if tab == 0x1B:
            return self.typespec(idx)
        return '?', f'table {tab:#x}'

    def typespec(self, i):
        sig = self.blob(self.tables[0x1B][i][0])
        name, _ = self.sig_type(sig, 0)
        asm = '?'
        m = re.match(r'^([^<\[]+)', name)
        base = m.group(1) if m else name
        for ri in range(len(self.tables.get(0x01, []))):
            a, n = self.typeref_name(ri)
            if n == base:
                asm = a
                break
        return asm, name

    def sig_type(self, b, p):
        e = b[p]
        p += 1
        if e in ELEM:
            return ELEM[e], p
        if e in (0x11, 0x12):  # VALUETYPE, CLASS
            v, p = self.cint(p, b)
            tab, idx = self.coded('TypeDefOrRef', v)
            return self.type_name(tab, idx)[1], p
        if e == 0x1D:  # SZARRAY
            t, p = self.sig_type(b, p)
            return t + '[]', p
        if e == 0x14:  # ARRAY
            t, p = self.sig_type(b, p)
            rank, p = self.cint(p, b)
            ns, p = self.cint(p, b)
            for _ in range(ns):
                _, p = self.cint(p, b)
            nl, p = self.cint(p, b)
            for _ in range(nl):
                _, p = self.cint(p, b)
            return t + '[' + ',' * (rank - 1) + ']', p
        if e in (0x0F, 0x10):  # PTR, BYREF
            t, p = self.sig_type(b, p)
            return t + ('*' if e == 0x0F else '&'), p
        if e == 0x15:  # GENERICINST
            g, p = self.sig_type(b, p)
            n, p = self.cint(p, b)
            args = []
            for _ in range(n):
                a, p = self.sig_type(b, p)
                args.append(a)
            return f"{g}<{', '.join(args)}>", p
        if e in (0x13, 0x1E):  # VAR, MVAR
            n, p = self.cint(p, b)
            return ('!' if e == 0x13 else '!!') + str(n), p
        if e in (0x1F, 0x20):  # CMOD
            _, p = self.cint(p, b)
            return self.sig_type(b, p)
        if e == 0x45:  # PINNED
            return self.sig_type(b, p)
        if e == 0x41:  # SENTINEL
            return '...', p
        return f'?{e:#x}', p

    def member_sig(self, b):
        k = b[0]
        p = 1
        if k == 0x06:
            t, _ = self.sig_type(b, p)
            return 'field', t
        if k & 0x10:
            _, p = self.cint(p, b)
        n, p = self.cint(p, b)
        ret, p = self.sig_type(b, p)
        args = []
        for _ in range(n):
            a, p = self.sig_type(b, p)
            args.append(a)
        return ('static ' if not k & 0x20 else '') + 'method', f"{ret} ({', '.join(args)})"

    def memberref(self, i):
        parent, name, sig = self.tables[0x0A][i]
        name = self.string(name)
        tab, idx = self.coded('MemberRefParent', parent)
        asm, tname = self.type_name(tab, idx)
        kind, s = self.member_sig(self.blob(sig))
        return asm, tname, name, kind, s

    def il_tokens(self):
        """Yields (opcode, token) for every token operand in every method body."""
        d = self.d
        for row in self.tables.get(0x06, []):
            rva = row[0]
            if not rva:
                continue
            p = self.off(rva)
            h = d[p]
            if h & 3 == 2:
                size, code = h >> 2, p + 1
            else:
                hsize = (struct.unpack_from('<H', d, p)[0] >> 12) * 4
                size = struct.unpack_from('<I', d, p + 4)[0]
                code = p + hsize
            q, end = code, code + size
            while q < end:
                op = d[q]
                q += 1
                if op == 0xFE:
                    op2 = d[q]
                    q += 1
                    n = OP2.get(op2, 0)
                    if n == 4 and op2 in (0x06, 0x07, 0x15, 0x16, 0x1C):
                        yield 0xFE00 | op2, struct.unpack_from('<I', d, q)[0]
                    q += n
                    continue
                n = OP1.get(op, 0)
                if n == 'S':
                    cnt = struct.unpack_from('<I', d, q)[0]
                    q += 4 + 4 * cnt
                    continue
                if n == 4 and op not in (0x20, 0x22, 0xDD) and not 0x38 <= op <= 0x44:
                    yield op, struct.unpack_from('<I', d, q)[0]
                q += n


def survey(path):
    a = Assembly(path)
    members = collections.Counter()
    types = collections.Counter()
    for op, tok in a.il_tokens():
        tab, idx = tok >> 24, (tok & 0xFFFFFF) - 1
        if tab == 0x0A:
            members[idx] += 1
        elif tab == 0x2B:
            mt, mi = a.coded('MethodDefOrRef', a.tables[0x2B][idx][0])
            if mt == 0x0A:
                members[mi] += 1
        elif tab in (0x01, 0x1B):
            types[(tab, idx)] += 1
    out = collections.defaultdict(lambda: collections.defaultdict(dict))
    for i in range(len(a.tables.get(0x0A, []))):
        asm, tname, name, kind, sig = a.memberref(i)
        if asm == '(this)':
            continue
        out[asm][tname][f'{name} : {sig}'] = dict(kind=kind, uses=members[i])
    for i in range(len(a.tables.get(0x01, []))):
        asm, tname = a.typeref_name(i)
        if asm != '(this)':
            out[asm].setdefault(tname, {})
    refs = []
    for row in a.tables.get(0x23, []):
        refs.append(f'{a.string(row[6])} {row[0]}.{row[1]}.{row[2]}.{row[3]}')
    return a, refs, out


def fna_index(src):
    """Type name -> set of identifiers that appear in its source files (rough)."""
    idx = collections.defaultdict(set)
    for root, _, files in os.walk(src):
        for f in files:
            if not f.endswith('.cs'):
                continue
            text = open(os.path.join(root, f), encoding='utf-8', errors='replace').read()
            for m in re.finditer(r'\b(?:class|struct|enum|interface|delegate\s+\S+)\s+(\w+)', text):
                idx[m.group(1)] |= set(re.findall(r'\b\w+\b', text))
    return idx


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('assembly')
    ap.add_argument('--json')
    ap.add_argument('--md')
    ap.add_argument('--fna-src')
    a = ap.parse_args()
    asm, refs, out = survey(a.assembly)
    fna = fna_index(a.fna_src) if a.fna_src else None
    report = {'assembly_refs': refs, 'cli_flags': asm.cli_flags,
              'tables': {f'{k:#04x}': v for k, v in asm.rows.items()}, 'refs': {}}
    lines = [f'# References of {os.path.basename(a.assembly)}', '', 'Assembly references: ' + ', '.join(refs), '']
    missing = []
    for asm_name in sorted(out):
        report['refs'][asm_name] = {}
        lines += [f'## {asm_name}', '']
        for t in sorted(out[asm_name]):
            ms = out[asm_name][t]
            total = sum(m['uses'] for m in ms.values())
            short = t.split('.')[-1].split('+')[-1].split('<')[0].split('`')[0]
            status = ''
            if fna is not None and asm_name.startswith('Microsoft.Xna'):
                if short not in fna:
                    status = ' **(no such type in FNA)**'
                    missing.append(f'{t} (type, {total} uses)')
            lines.append(f'- `{t}` ({total} uses){status}')
            report['refs'][asm_name][t] = {}
            for m in sorted(ms):
                info = dict(ms[m])
                mname = m.split(' : ')[0].replace('get_', '').replace('set_', '').replace('add_', '').replace(
                    'remove_', '')
                if fna is not None and asm_name.startswith('Microsoft.Xna') and short in fna:
                    if mname.startswith('op_'):
                        mname = 'operator'
                    elif mname == 'Item':
                        mname = 'this'
                    if mname not in ('.ctor', '.cctor') and mname not in fna[short]:
                        info['fna'] = 'missing'
                        missing.append(f'{t}.{m} ({info["uses"]} uses)')
                report['refs'][asm_name][t][m] = info
                flag = ' **(not found in FNA)**' if info.get('fna') == 'missing' else ''
                lines.append(f'  - `{m}` x{info["uses"]}{flag}')
        lines.append('')
    if fna is not None:
        lines[4:4] = ['## XNA names not found in FNA', ''] + [f'- {m}' for m in missing] + ['']
        report['missing_in_fna'] = missing
    if a.json:
        json.dump(report, open(a.json, 'w'), indent=1)
    if a.md:
        open(a.md, 'w').write('\n'.join(lines) + '\n')
    print(f'{sum(len(v) for v in out.values())} external types from {len(out)} assemblies;',
          f'{len(missing)} XNA names not found in FNA' if fna is not None else '')


if __name__ == '__main__':
    sys.exit(main())
