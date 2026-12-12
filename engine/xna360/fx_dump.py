"""Dumps every Xbox 360 shader in XNA effect files: its constant table (which parameter or sampler sits in which
register) and the Xenos microcode disassembly from xenos_disasm. The output is what an HLSL rewrite is written from.

Usage: python -I fx_dump.py <xenos_disasm binary> <out_dir> <effect.xnb> [...]   (uncompressed XNBs: run xnb_unpack)
"""
import os
import struct
import subprocess
import sys

SETS = {0: 'bool', 1: 'int4', 2: 'float4', 3: 'sampler'}


def ctab(blob):
    """Parses the big-endian D3D constant table whose offset is in the blob header (dword 4)."""
    off = struct.unpack_from('>I', blob, 16)[0]
    c = blob[off + 4:]   # a size dword comes first
    size, creator, version, count, info, flags, target = struct.unpack_from('>7I', c, 0)
    assert size == 0x1C, size

    def s(o):
        return c[o:c.index(b'\0', o)].decode('latin1')
    out = []
    for i in range(count):
        name, rset, ridx, rcount, _, tinfo, default = struct.unpack_from('>IHHHHII', c, info + i * 20)
        out.append(dict(name=s(name), set=SETS.get(rset, rset), index=ridx, count=rcount))
    return s(target), s(creator), out


def main(disasm, out_dir, *files):
    os.makedirs(out_dir, exist_ok=True)
    for path in files:
        d = open(path, 'rb').read()
        name = os.path.splitext(os.path.basename(path))[0]
        lines = [f'# {name}', '']
        i = d.find(b'\x10\x2a\x11')
        if i < 0:
            print(f'{path}: no shader blob')
            continue
        target, creator, consts = ctab(d[i:])
        lines += [f'Target {target}, compiled by {creator}.', '', '| Parameter | Register |', '|---|---|']
        for k in consts:
            reg = {'float4': 'c', 'sampler': 's', 'bool': 'b', 'int4': 'i'}.get(k['set'], '?')
            span = f"{reg}{k['index']}" + (f"-{reg}{k['index'] + k['count'] - 1}" if k['count'] > 1 else '')
            lines.append(f"| `{k['name']}` | {span} |")
        tech = [t for t in d[60:].split(b'\0') if t.endswith(b'Technique')]
        if tech:
            lines += ['', 'Technique: ' + ', '.join(t.decode('latin1').split('\x00')[-1] for t in tech[:1])]
        blob = d[i:]
        data_off, ph = struct.unpack_from('>I', blob, 4)[0], struct.unpack_from('>I', blob, 24)[0]
        lit_size = struct.unpack_from('>I', blob, ph)[0]
        lits = struct.unpack_from(f'>{lit_size // 4}f', blob, data_off) if lit_size else ()
        if lits:
            lines += ['', 'Literal constants in the shader, in order (four per register): ' +
                      ', '.join(f'{v:g}' for v in lits)]
        dis = subprocess.run([disasm, path], stdout=subprocess.PIPE, text=True).stdout
        lines += ['', 'Microcode (samplers are tf<n>, float constants c<n>):', '', '```', dis.strip(), '```', '']
        open(os.path.join(out_dir, name + '.md'), 'w').write('\n'.join(lines))
        print(f'{name}: {len(consts)} constants, {dis.count(chr(10))} lines')


if __name__ == '__main__':
    main(*sys.argv[1:])
