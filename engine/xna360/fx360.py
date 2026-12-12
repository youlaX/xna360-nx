"""Reads and writes D3DX effect binaries (fx_2_0, 'FEFF0901'), the format XNA effects use: big-endian as the Xbox 360
compiler wrote them, little-endian as MojoShader (FNA) reads them. The layout follows MojoShader's own parser
(mojoshader_effects.c): a header, a data area ("base") holding types, values and strings, the parameter and technique
tables, then the small and large object tables (strings, sampler mappings, shader bytecode).

    eff = parse(data, be=True)      # -> dict
    data = write(eff)               # little-endian

Only what XNA effects use is supported: scalar/vector/matrix parameters, sampler and object parameters, annotations,
techniques, passes and their states, small and large objects.
"""
import struct

SCALAR, VECTOR, MROWS, MCOLS, OBJECT, STRUCT = range(6)
T_STRING, T_SAMPLER, T_SAMPLERCUBE, T_PIXELSHADER, T_VERTEXSHADER = 4, 10, 14, 15, 16
SAMP_TEXTURE = 4


class Reader:
    def __init__(self, data, be):
        self.d, self.e = data, '>' if be else '<'

    def u32(self, off):
        return struct.unpack_from(self.e + 'I', self.d, off)[0]

    def string(self, base, off):
        n = self.u32(base + off)
        return None if n == 0 else self.d[base + off + 4: base + off + 4 + n]


def parse(data, be=True):
    r = Reader(data, be)
    magic = r.u32(0)
    p = 4
    if magic == 0xBCF00BCF:                      # XNA 4 wrapper
        p = r.u32(4)
        magic = r.u32(p); p += 4
    assert magic == 0xFEFF0901, hex(magic)
    off = r.u32(p); p += 4
    base = p
    p = base + off
    objects = {}

    def value(toff, voff):
        t = base + toff
        typ, cls, name, sem, nel = (r.u32(t + 4 * i) for i in range(5))
        v = dict(type=typ, cls=cls, name=r.string(base, name), semantic=r.string(base, sem), elements=nel)
        if cls in (SCALAR, VECTOR, MROWS, MCOLS):
            cols, rows = r.u32(t + 20), r.u32(t + 24)
            n = cols * rows * max(nel, 1)
            v.update(cols=cols, rows=rows, raw=[r.u32(base + voff + 4 * i) for i in range(n)])
        elif cls == OBJECT:
            if T_SAMPLER <= typ <= T_SAMPLERCUBE:
                q = base + voff
                ns = r.u32(q); q += 4
                states = []
                for _ in range(ns):
                    st, unk, sto, svo = (r.u32(q + 4 * i) for i in range(4)); q += 16
                    states.append(dict(type=st, unk=unk, value=value(sto, svo)))
                v['states'] = states
            else:
                n = max(nel, 1)
                v['objects'] = [r.u32(base + voff + 4 * i) for i in range(n)]
                for o in v['objects']:
                    objects.setdefault(o, {})['type'] = typ
        elif cls == STRUCT:
            raise NotImplementedError('struct parameters')
        if cls == OBJECT and 'states' in v:
            for s in v['states']:
                if s['type'] & ~0xA0 == SAMP_TEXTURE:
                    objects.setdefault(s['value']['objects'][0], {})['type'] = typ
        return v

    def annos(n):
        nonlocal p
        out = []
        for _ in range(n):
            to, vo = r.u32(p), r.u32(p + 4); p += 8
            out.append(value(to, vo))
        return out

    nparams, ntech, unk, nobj = (r.u32(p + 4 * i) for i in range(4)); p += 16
    params = []
    for _ in range(nparams):
        to, vo, flags, na = (r.u32(p + 4 * i) for i in range(4)); p += 16
        a = annos(na)
        params.append(dict(value=value(to, vo), flags=flags, annotations=a))
    techs = []
    for _ in range(ntech):
        name, na, npass = r.u32(p), r.u32(p + 4), r.u32(p + 8); p += 12
        a = annos(na)
        passes = []
        for _ in range(npass):
            pname, pna, nst = r.u32(p), r.u32(p + 4), r.u32(p + 8); p += 12
            pa = annos(pna)
            states = []
            for _ in range(nst):
                st, unk2, to, vo = (r.u32(p + 4 * i) for i in range(4)); p += 16
                states.append(dict(type=st, unk=unk2, value=value(to, vo)))
            passes.append(dict(name=r.string(base, pname), annotations=pa, states=states))
        techs.append(dict(name=r.string(base, name), annotations=a, passes=passes))
    nsmall, nlarge = r.u32(p), r.u32(p + 4); p += 8
    small = []
    for _ in range(nsmall):
        idx, ln = r.u32(p), r.u32(p + 4); p += 8
        small.append(dict(index=idx, data=data[p:p + ln]))
        p += (ln + 3) & ~3
    large = []
    for _ in range(nlarge):
        tech, idx, unk3, state, typ, ln = (r.u32(p + 4 * i) for i in range(6)); p += 24
        large.append(dict(technique=tech, index=idx, unk=unk3, state=state, type=typ, data=data[p:p + ln]))
        p += (ln + 3) & ~3
    return dict(params=params, techniques=techs, unk=unk, object_count=nobj, objects=objects,
                small=small, large=large, be=be)


def write(eff):
    """Little-endian effect from a parsed effect. Values in 'raw' are 32-bit words, copied as they are (floats and
    ints alike), so a big-endian parse converts by being written here."""
    base = bytearray()

    def u32(x):
        return struct.pack('<I', x & 0xFFFFFFFF)

    def put(b):
        off = len(base)
        base.extend(b)
        while len(base) % 4:
            base.append(0)
        return off

    strings = {}

    def string(s):
        if s is None:
            return put(u32(0))
        if s not in strings:
            strings[s] = put(u32(len(s)) + s)
        return strings[s]

    def value(v):
        """Returns (type offset, value offset)."""
        name, sem = string(v['name']), string(v['semantic'])
        t = u32(v['type']) + u32(v['cls']) + u32(name) + u32(sem) + u32(v['elements'])
        if v['cls'] in (SCALAR, VECTOR, MROWS, MCOLS):
            to = put(t + u32(v['cols']) + u32(v['rows']))
            vo = put(b''.join(u32(x) for x in v['raw']) or u32(0))
        elif 'states' in v:
            to = put(t)
            subs = [(s, value(s['value'])) for s in v['states']]
            vo = put(u32(len(subs)) + b''.join(u32(s['type']) + u32(s['unk']) + u32(a) + u32(b) for s, (a, b) in subs))
        else:
            to = put(t)
            vo = put(b''.join(u32(o) for o in v['objects']))
        return to, vo

    body = bytearray()
    body += u32(len(eff['params'])) + u32(len(eff['techniques'])) + u32(eff['unk']) + u32(eff['object_count'])

    def annos(a):
        out = bytearray()
        for v in a:
            to, vo = value(v)
            out += u32(to) + u32(vo)
        return out

    for prm in eff['params']:
        a = annos(prm['annotations'])
        to, vo = value(prm['value'])
        body += u32(to) + u32(vo) + u32(prm['flags']) + u32(len(prm['annotations'])) + a
    for t in eff['techniques']:
        body += u32(string(t['name'])) + u32(len(t['annotations'])) + u32(len(t['passes'])) + annos(t['annotations'])
        for ps in t['passes']:
            body += u32(string(ps['name'])) + u32(len(ps['annotations'])) + u32(len(ps['states']))
            body += annos(ps['annotations'])
            for s in ps['states']:
                to, vo = value(s['value'])
                body += u32(s['type']) + u32(s['unk']) + u32(to) + u32(vo)
    body += u32(len(eff['small'])) + u32(len(eff['large']))

    def blob(b):
        return bytes(b) + b'\0' * (-len(b) % 4)
    for o in eff['small']:
        body += u32(o['index']) + u32(len(o['data'])) + blob(o['data'])
    for o in eff['large']:
        body += (u32(o['technique']) + u32(o['index']) + u32(o['unk']) + u32(o['state']) + u32(o['type']) +
                 u32(len(o['data'])) + blob(o['data']))
    return u32(0xFEFF0901) + u32(len(base)) + bytes(base) + bytes(body)


def describe(eff):
    out = []
    for prm in eff['params']:
        v = prm['value']
        extra = (f" {v['rows']}x{v['cols']}" if 'cols' in v else '') + (f" states={[(s['type'], s['value'].get('objects')) for s in v['states']]}" if 'states' in v else '') + (f" objects={v['objects']}" if 'objects' in v else '')
        out.append(f"param {v['name']} type={v['type']} class={v['cls']} el={v['elements']}{extra} annos={len(prm['annotations'])}")
    for t in eff['techniques']:
        out.append(f"technique {t['name']}")
        for ps in t['passes']:
            out.append(f"  pass {ps['name']}: " + ', '.join(f"{s['type']}={s['value'].get('objects', s['value'].get('raw'))}" for s in ps['states']))
    out.append(f"objects {eff['object_count']} small={[(o['index'], len(o['data'])) for o in eff['small']]} "
               f"large={[(o['technique'], o['index'], o['state'], o['type'], len(o['data'])) for o in eff['large']]}")
    return '\n'.join(out)


def from_xnb(path):
    """The effect bytes of an uncompressed XNA 3.1 effect XNB, and the XNB bytes before them."""
    d = open(path, 'rb').read()
    i = d.find(bytes.fromhex('feff0901'))
    if i < 0:
        i = d.find(bytes.fromhex('0109fffe'))
    n = struct.unpack_from('<I', d, i - 4)[0]
    assert i + n == len(d), (path, i, n, len(d))
    return d[:i - 4], d[i:]


if __name__ == '__main__':
    import sys
    for path in sys.argv[1:]:
        _, fx = from_xnb(path)
        print('==', path)
        print(describe(parse(fx, be=True)))
