"""Ports the Xbox 360 effects of an XNA 3.1 game to effects FNA loads: for each effect XNB (uncompressed, from
xnb_unpack), the Xenos pixel shader is translated to ps_3_0 (xenos_to_ps3.py), the effect is rewritten little-endian
with its parameters, techniques and passes unchanged (fx360.py), and a new XNB is written with the same header.

Usage: python -I fx_port.py <xenos_disasm binary> <out_dir> <effect.xnb> [...]

Supports what XNA SpriteBatch effects need: one pass per technique with a pixel shader and no vertex shader.
"""
import os
import struct
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import fx360            # noqa: E402
import xenos_to_ps3     # noqa: E402

XBOX_PIXELSHADER_STATE, PC_PIXELSHADER_STATE = 93, 147


def shader_info(blob):
    """Constant table (little-endian, without the 'CTAB' tag), sampler registers, float literals, loop counts."""
    be = lambda o: struct.unpack_from('>I', blob, o)[0]
    data_off, ph = be(4), be(24)
    lit_size = be(ph)
    lits = list(struct.unpack_from(f'>{lit_size // 4}f', blob, data_off)) if lit_size else []
    lits += [0.0] * (16 - len(lits))
    off = be(16)
    c = blob[off + 4:]
    u32 = lambda o: struct.unpack_from('>I', c, o)[0]
    u16 = lambda o: struct.unpack_from('>H', c, o)[0]
    size, creator, version, count, info, flags, target = (u32(4 * i) for i in range(7))
    s = lambda o: c[o:c.index(b'\0', o) + 1]
    consts = []
    for i in range(count):
        o = info + 20 * i
        name, rset, ridx, rcnt, tinfo = u32(o), u16(o + 4), u16(o + 6), u16(o + 8), u32(o + 12)
        t = [u16(tinfo + 2 * k) for k in range(6)]
        if t[5]:
            raise ValueError('struct constants are not supported')
        consts.append(dict(name=s(name), set=rset, index=ridx, count=rcnt, type=t))
    # little-endian table: header, infos, type infos, strings
    hdr, nfo = 28, 20 * len(consts)
    tbase = hdr + nfo
    sbase = tbase + 16 * len(consts)
    strings = bytearray()
    def string(b):
        o = sbase + len(strings)
        strings.extend(b)
        return o
    creator_o = string(b'dishwasher-nx fx_port\0')
    target_o = string(b'ps_3_0\0')
    infos, types = bytearray(), bytearray()
    for i, k in enumerate(consts):
        infos += struct.pack('<IHHHHII', string(k['name']), k['set'], k['index'], k['count'], 0, tbase + 16 * i, 0)
        types += struct.pack('<6HI', *k['type'], 0)
    table = struct.pack('<7I', 28, creator_o, 0xFFFF0300, len(consts), hdr, 0, target_o) + infos + types + strings
    samplers = sorted(k['index'] for k in consts if k['set'] == 3)
    # loop constants: in the area between the constant table and the program header, a 0x..9C0001 word is
    # followed by the packed Xenos loop constant (count in bits 0-7); the compiler puts them at i31 down.
    loops = {}
    words = [be(o) for o in range(off, ph, 4)]
    found = [words[i + 1] for i in range(len(words) - 1) if words[i] & 0x00FFFFFF == 0x009C0001]
    for n, w in enumerate(found):
        loops[31 - n] = w & 0xFF
    return table, samplers, lits, loops


def main(disasm, out_dir, *files):
    os.makedirs(out_dir, exist_ok=True)
    for path in files:
        name = os.path.basename(path)
        head, fx = fx360.from_xnb(path)
        eff = fx360.parse(fx, be=True)
        assert len(eff['large']) == 1 and not eff['small'], name
        large = eff['large'][0]
        blob = large['data']
        table, samplers, lits, loops = shader_info(blob)
        text = subprocess.run([disasm, path], stdout=subprocess.PIPE, text=True, check=True).stdout
        if 'loop' in text and not loops:
            raise ValueError(f'{name}: loop without a loop constant')
        ps3 = xenos_to_ps3.translate(text, lits, loops, table, samplers)
        for t in eff['techniques']:
            for p in t['passes']:
                for st in p['states']:
                    if st['type'] == XBOX_PIXELSHADER_STATE:
                        st['type'] = PC_PIXELSHADER_STATE
                    else:
                        raise ValueError(f'{name}: pass state {st["type"]} has no mapping')
        large['data'] = ps3
        out = fx360.write(eff)
        assert head[:3] == b'XNB'
        xnb = bytearray(head + struct.pack('<I', len(out)) + out)
        struct.pack_into('<I', xnb, 6, len(xnb))
        open(os.path.join(out_dir, name), 'wb').write(bytes(xnb))
        print(f'{name}: {len(ps3) // 4} tokens, loops {loops or "-"}, samplers {samplers}')


if __name__ == '__main__':
    main(*sys.argv[1:])
