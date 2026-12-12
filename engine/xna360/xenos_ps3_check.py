"""Checks xenos_to_ps3 by running both programs on the CPU: the Xenos disassembly through an interpreter written from
ucode.h's opcode definitions, and the ps_3_0 bytecode through an interpreter of the D3D9 instructions the translator
emits. Random texture coordinates, parameters and textures; the outputs must agree.

Usage: python -I xenos_ps3_check.py <xenos_disasm binary> <effect.xnb (Xbox)> [...]   (exit 1 on a mismatch)
"""
import math
import os
import random
import struct
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import fx360            # noqa: E402
import fx_port          # noqa: E402
import xenos_to_ps3 as X  # noqa: E402


def texture(unit, uv):
    """A deterministic, non-trivial function of (unit, u, v): stands in for a texture."""
    u, v = uv[0], uv[1]
    return [0.5 + 0.5 * math.sin(3.1 * u + 1.7 * v + unit + k) for k in range(4)]


def floor(x):
    return math.floor(x)


# ------------------------------------------------------------------ Xenos interpreter
def run_xenos(items, consts, lits, loops, uv):
    r = {i: [0.0] * 4 for i in range(64)}
    r[0] = [uv[0], uv[1], 0.0, 0.0]
    out = [0.0] * 4
    st = dict(ps=0.0, p=False)

    def c(n):
        if n >= 252:
            return lits[4 * (n - 252): 4 * (n - 252) + 4]
        return consts.get(n, [0.0] * 4)

    def src(t):
        m = X.SRC_RE.match(t.strip())
        neg, _, absn, rn, cn, swz = m.groups()
        swz = swz or 'xyzw'
        base = [abs(x) for x in r[int(absn)]] if absn is not None else r[int(rn)] if rn is not None else c(int(cn))
        vals = [base['xyzw'.index(ch)] for ch in swz]
        return [-v for v in vals] if neg else vals

    def full(v):
        return (v + [v[-1]] * 4)[:4]

    def write(dtext, vals):
        kind, num, spec, mask = X.parse_dst(dtext)
        target = out if kind == 'o' else r[num]
        for i, sp in enumerate(spec):
            if sp == 'v':
                target[i] = vals[i]
            elif sp in ('0', '1'):
                target[i] = float(sp)

    def vec(ins):
        op = ins['op']
        s = [full(src(t)) for t in ins['srcs']]
        newp = None
        if op == 'add': v = [a + b for a, b in zip(s[0], s[1])]
        elif op == 'mul': v = [a * b for a, b in zip(s[0], s[1])]
        elif op == 'mad': v = [a * b + d for a, b, d in zip(*s)]
        elif op == 'max': v = [a if a >= b else b for a, b in zip(s[0], s[1])]
        elif op == 'min': v = [a if a < b else b for a, b in zip(s[0], s[1])]
        elif op == 'dp3': v = [sum(s[0][i] * s[1][i] for i in range(3))] * 4
        elif op == 'dp4': v = [sum(s[0][i] * s[1][i] for i in range(4))] * 4
        elif op == 'dp2add': v = [s[0][0] * s[1][0] + s[0][1] * s[1][1] + s[2][0]] * 4
        elif op == 'cndeq': v = [b if a == 0 else d for a, b, d in zip(*s)]
        elif op == 'cndge': v = [b if a >= 0 else d for a, b, d in zip(*s)]
        elif op == 'cndgt': v = [b if a > 0 else d for a, b, d in zip(*s)]
        elif op == 'sgt': v = [1.0 if a > b else 0.0 for a, b in zip(s[0], s[1])]
        elif op == 'sge': v = [1.0 if a >= b else 0.0 for a, b in zip(s[0], s[1])]
        elif op == 'seq': v = [1.0 if a == b else 0.0 for a, b in zip(s[0], s[1])]
        elif op == 'sne': v = [1.0 if a != b else 0.0 for a, b in zip(s[0], s[1])]
        elif op == 'frc': v = [a - floor(a) for a in s[0]]
        elif op == 'floor': v = [float(floor(a)) for a in s[0]]
        elif op == 'trunc': v = [float(floor(a)) if a >= 0 else -float(floor(-a)) for a in s[0]]
        elif op.endswith('_push'):
            test = {'eq': lambda b: b == 0, 'ne': lambda b: b != 0, 'gt': lambda b: b > 0, 'ge': lambda b: b >= 0}[op[5:7]]
            newp = s[0][3] == 0 and test(s[1][3])
            v = [0.0 if (s[0][0] == 0 and test(s[1][0])) else s[0][0] + 1.0] * 4
        else:
            raise ValueError(op)
        return v, newp

    def sca(ins):
        op = ins['op']
        s = [src(t) for t in ins['srcs']]
        a = s[0][0]
        b = s[0][1] if len(s[0]) > 1 else s[0][0]
        ps = st['ps']
        newp = None
        if op == 'adds': v = a + b
        elif op == 'subs': v = a - b
        elif op == 'muls': v = a * b
        elif op == 'maxs': v = a if a >= b else b
        elif op == 'mins': v = a if a < b else b
        elif op == 'adds_prev': v = a + ps
        elif op == 'subs_prev': v = a - ps
        elif op == 'muls_prev': v = a * ps
        elif op in ('addsc', 'mulsc', 'subsc'):
            y = s[1][0]
            v = a + y if op == 'addsc' else a * y if op == 'mulsc' else a - y
        elif op == 'movs': v = a
        elif op == 'rcp': v = 1.0 / a if a != 0 else math.inf
        elif op == 'rsq': v = 1.0 / math.sqrt(abs(a)) if a != 0 else math.inf
        elif op == 'sqrt': v = math.sqrt(a) if a >= 0 else math.nan
        elif op == 'sgts': v = 1.0 if a > 0 else 0.0
        elif op == 'sges': v = 1.0 if a >= 0 else 0.0
        elif op == 'seqs': v = 1.0 if a == 0 else 0.0
        elif op == 'snes': v = 1.0 if a != 0 else 0.0
        elif op == 'frcs': v = a - floor(a)
        elif op == 'floors': v = float(floor(a))
        elif op == 'truncs': v = float(floor(a)) if a >= 0 else -float(floor(-a))
        elif op in ('setp_gt', 'setp_ge', 'setp_eq', 'setp_ne'):
            newp = {'gt': a > 0, 'ge': a >= 0, 'eq': a == 0, 'ne': a != 0}[op[5:]]
            v = 0.0 if newp else 1.0
        elif op == 'setp_inv':
            newp = a == 1.0
            v = 0.0 if newp else (1.0 if a == 0 else a)
        else:
            raise ValueError(op)
        return [v] * 4, newp

    def runs(pred, active):
        return active and (pred is None or pred == st['p'])

    pc, active, region, stack = 0, True, None, []
    while pc < len(items):
        it = items[pc]
        if it[0] == 'alu':
            vi, si = it[1], it[2]
            vr = sr = None
            if vi and runs(vi['pred'], active):
                vr = vec(vi)
            if si and runs(si['pred'], active):
                sr = sca(si)
            if vr:
                write(vi['dst'], vr[0])
                if vr[1] is not None:
                    st['p'] = vr[1]
            if sr:
                write(si['dst'], sr[0])
                st['ps'] = sr[0][0]
                if sr[1] is not None:
                    st['p'] = sr[1]
        elif it[0] == 'fetch':
            _, pred, d, coord, tf = it
            if runs(pred, active):
                t = texture(tf, src(coord))
                kind, num, spec, mask = X.parse_dst(d)
                target = out if kind == 'o' else r[num]
                for i, ch in enumerate(mask):
                    if ch in 'xyzw':
                        target[i] = t['xyzw'.index(ch)]
                    elif ch in '01':
                        target[i] = float(ch)
        elif it[0] == 'loop':
            stack.append([pc, loops[it[1]]])
            if stack[-1][1] == 0:
                raise ValueError('empty loop')
        elif it[0] == 'endloop':
            stack[-1][1] -= 1
            if stack[-1][1] > 0:
                pc = stack[-1][0]
            else:
                stack.pop()
        elif it[0] == 'jmp':
            if it[1] == st['p']:
                region = it[2]
                active = False
        elif it[0] == 'label':
            if region == it[1]:
                active, region = True, None
        pc += 1
    return out


# ------------------------------------------------------------------ ps_3_0 interpreter (the instructions X emits)
def run_ps3(code, consts, uv):
    toks = struct.unpack(f'<{len(code) // 4}I', code)
    regs = {}

    def get(rt, n):
        return regs.setdefault((rt, n), [0.0] * 4)

    regs[(X.RT_INPUT, 0)] = [uv[0], uv[1], 0.0, 1.0]
    for n, v in consts.items():
        regs[(X.RT_CONST, n)] = list(v)

    def rtype(t):
        return ((t >> 28) & 7) | ((t >> 8) & 0x18)

    def src(t):
        v = get(rtype(t), t & 0x7FF)
        sw = (t >> 16) & 0xFF
        vals = [v[(sw >> (2 * i)) & 3] for i in range(4)]
        mod = (t >> 24) & 0xF
        if mod in (X.MOD_ABS, X.MOD_ABSNEG):
            vals = [abs(x) for x in vals]
        if mod in (X.MOD_NEG, X.MOD_ABSNEG):
            vals = [-x for x in vals]
        return vals

    def put(t, vals):
        reg = get(rtype(t), t & 0x7FF)
        m = (t >> 16) & 0xF
        for i in range(4):
            if m & (1 << i):
                reg[i] = vals[i]

    # pass 1: instruction list
    ins = []
    i = 1
    while i < len(toks):
        t = toks[i]
        op = t & 0xFFFF
        if op == 0xFFFF:
            break
        if op == 0xFFFE:
            i += 1 + ((t >> 16) & 0x7FFF)
            continue
        n = (t >> 24) & 0xF
        ins.append((op, toks[i + 1: i + 1 + n]))
        i += 1 + n
    O = X.OP
    ints = {}
    pc, stack = 0, []
    f = lambda w: struct.unpack('<f', struct.pack('<I', w))[0]
    while pc < len(ins):
        op, a = ins[pc]
        if op == O['dcl']:
            pass
        elif op == O['defn']:
            regs[(X.RT_CONST, a[0] & 0x7FF)] = [f(w) for w in a[1:5]]
        elif op == O['defi']:
            ints[a[0] & 0x7FF] = a[1]
        elif op == O['rep']:
            stack.append([pc, ints[a[0] & 0x7FF]])
        elif op == O['endrep']:
            stack[-1][1] -= 1
            if stack[-1][1] > 0:
                pc = stack[-1][0]
            else:
                stack.pop()
        elif op == O['tex']:
            uvv = src(a[1])
            put(a[0], texture(a[2] & 0x7FF, uvv))
        else:
            s = [src(t) for t in a[1:]]
            if op == O['mov']: v = s[0]
            elif op == O['add']: v = [x + y for x, y in zip(s[0], s[1])]
            elif op == O['mul']: v = [x * y for x, y in zip(s[0], s[1])]
            elif op == O['mad']: v = [x * y + z for x, y, z in zip(*s)]
            elif op == O['max']: v = [x if x >= y else y for x, y in zip(s[0], s[1])]
            elif op == O['min']: v = [x if x < y else y for x, y in zip(s[0], s[1])]
            elif op == O['dp3']: v = [sum(s[0][k] * s[1][k] for k in range(3))] * 4
            elif op == O['dp4']: v = [sum(s[0][k] * s[1][k] for k in range(4))] * 4
            elif op == O['dp2add']: v = [s[0][0] * s[1][0] + s[0][1] * s[1][1] + s[2][0]] * 4
            elif op == O['cmp']: v = [y if x >= 0 else z for x, y, z in zip(*s)]
            elif op == O['frc']: v = [x - floor(x) for x in s[0]]
            elif op == O['rcp']: v = [1.0 / s[0][0] if s[0][0] != 0 else math.inf] * 4
            elif op == O['rsq']: v = [1.0 / math.sqrt(abs(s[0][0])) if s[0][0] != 0 else math.inf] * 4
            else:
                raise ValueError(f'ps3 op {op}')
            put(a[0], v)
        pc += 1
    return get(X.RT_COLOROUT, 0)


def close(a, b):
    for x, y in zip(a, b):
        if math.isnan(x) and math.isnan(y):
            continue
        if math.isinf(x) or math.isinf(y):
            if x != y:
                return False
            continue
        if abs(x - y) > 1e-4 * max(1.0, abs(x), abs(y)):
            return False
    return True


def main(disasm, *files):
    bad = 0
    rnd = random.Random(1)
    for path in files:
        name = os.path.basename(path)
        head, fx = fx360.from_xnb(path)
        eff = fx360.parse(fx, be=True)
        blob = eff['large'][0]['data']
        table, samplers, lits, loops = fx_port.shader_info(blob)
        text = subprocess.run([disasm, path], stdout=subprocess.PIPE, text=True, check=True).stdout
        code = X.translate(text, lits, loops, table, samplers)
        items = X.parse(text)
        fails = 0
        for trial in range(300):
            uv = [rnd.uniform(-0.2, 1.2), rnd.uniform(-0.2, 1.2)]
            # parameters: random, with exact 0, 1 and equal values often, to reach the == branches
            consts = {}
            for n in range(32):
                consts[n] = [rnd.choice([0.0, 1.0, -1.0, 0.5, rnd.uniform(-2, 2), rnd.uniform(-2, 2)]) for _ in range(4)]
            a = run_xenos(items, consts, lits, loops, uv)
            b = run_ps3(code, consts, uv)
            if not close(a, b):
                fails += 1
                if fails <= 2:
                    print(f'  {name} uv={uv} xenos={a} ps3={b}')
        print(f'{name}: {300 - fails}/300 match')
        bad += fails > 0
    return 1 if bad else 0


if __name__ == '__main__':
    sys.exit(main(*sys.argv[1:]))
