"""Translates an Xbox 360 (Xenos) pixel shader, as xenos_disasm prints it, into Direct3D 9 ps_3_0 bytecode that
MojoShader (FNA) runs. Written for the SpriteBatch effects of XNA games: texture coordinates arrive in r0, samplers
are tf<n> -> s<n>, the result goes to oC0.

Opcode semantics are those of the Xenos ALU as documented in ReXGlue's ucode.h (include/rex/graphics/format/ucode.h).
The translation keeps the Xenos register file (r<n> -> r<n>) and emulates what ps_3_0 lacks:
  - vector + scalar co-issue: both results are computed from the old registers into scratch registers, then written;
  - ps (the previous scalar result) lives in a temp; so does the predicate p0 (1.0 or 0.0);
  - predicated instructions become selects (cmp) between the old and the new value, so no ps_3_0 predicates or
    branches are needed; Xenos loops become rep with an integer constant;
  - literal constants c252-c255 move to c(LIT_BASE)..; helper constants sit below them.

    ps3 = translate(disasm_text, literals=[16 floats], loop_counts={31: 7}, ctab=[...])   # -> bytes
"""
import re
import struct

# ---------------------------------------------------------------- D3D9 shader bytecode encoding
OP = dict(nop=0, mov=1, add=2, sub=3, mad=4, mul=5, rcp=6, rsq=7, dp3=8, dp4=9, min=10, max=11, slt=12, sge=13,
          frc=19, rep=38, endrep=39, dcl=31, defi=48, tex=66, defn=81, cmp=88, dp2add=90)
RT_TEMP, RT_INPUT, RT_CONST, RT_CONSTINT, RT_COLOROUT, RT_SAMPLER = 0, 1, 2, 7, 8, 10
MOD_NONE, MOD_NEG, MOD_ABS, MOD_ABSNEG = 0, 1, 0xB, 0xC
COMP = 'xyzw'

LIT_BASE = 220          # c252..c255 -> c220..c223
HELP = 219              # c219 = (0, 1, 0.5, -1)
# scratch temps
VEC, SCA, PS, PRED, T1, T2, T3, FETCH, OUT, ACT, GATE_A, GATE_B = 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31


def regtype_bits(t):
    return ((t & 7) << 28) | ((t & 0x18) << 8)


class Src:
    def __init__(self, rtype, num, swz='xyzw', mod=MOD_NONE):
        assert len(swz) == 4, swz
        self.rtype, self.num, self.swz, self.mod = rtype, num, swz, mod

    def token(self):
        s = 0
        for i, ch in enumerate(self.swz):
            s |= COMP.index(ch) << (2 * i)
        return 0x80000000 | regtype_bits(self.rtype) | self.num | (s << 16) | (self.mod << 24)

    def neg(self):
        m = {MOD_NONE: MOD_NEG, MOD_NEG: MOD_NONE, MOD_ABS: MOD_ABSNEG, MOD_ABSNEG: MOD_ABS}[self.mod]
        s = Src(self.rtype, self.num, self.swz, m)
        if hasattr(self, 'scalar_comps'):
            s.scalar_comps = self.scalar_comps
        return s

    def rep(self, i):
        """Replicates component i of this operand's swizzle."""
        return Src(self.rtype, self.num, self.swz[i] * 4, self.mod)


def dst(rtype, num, mask='xyzw'):
    m = sum(1 << COMP.index(c) for c in mask)
    return 0x80000000 | regtype_bits(rtype) | num | (m << 16)


def T(num, swz='xyzw', mod=MOD_NONE):
    return Src(RT_TEMP, num, swz, mod)


def H(i):
    """Helper constant: 0 -> 0.0, 1 -> 1.0, 2 -> 0.5, 3 -> -1.0, replicated."""
    return Src(RT_CONST, HELP, 'xyzw'[i] * 4)


class Asm:
    def __init__(self):
        self.tokens = []

    def ins(self, op, d, *srcs):
        toks = ([d] if d is not None else []) + [s.token() for s in srcs]
        self.tokens += [OP[op] | (len(toks) << 24)] + toks

    def raw(self, op, toks):
        self.tokens += [OP[op] | (len(toks) << 24)] + toks


# ---------------------------------------------------------------- Xenos disassembly parsing
SRC_RE = re.compile(r'^(-)?(r_abs\[(\d+)\]|r(\d+)|c(\d+))(?:\.([xyzw]{1,4}))?$')
DST_RE = re.compile(r'^(r(\d+)|oC(\d+))(?:\.([xyzw01_]*))?$')


def parse_src(text, consts):
    m = SRC_RE.match(text.strip())
    if not m:
        raise ValueError('source: ' + text)
    neg, _, absnum, rnum, cnum, swz = m.groups()
    swz = swz or 'xyzw'
    if absnum is not None:
        s = Src(RT_TEMP, int(absnum), (swz + swz[-1] * 4)[:4], MOD_ABS)
    elif rnum is not None:
        s = Src(RT_TEMP, int(rnum), (swz + swz[-1] * 4)[:4])
    else:
        s = Src(RT_CONST, consts(int(cnum)), (swz + swz[-1] * 4)[:4])
    s.scalar_comps = swz          # as written: 'x', 'xx', 'xyzw', ...
    return s.neg() if neg else s


def parse_dst(text):
    """-> (kind, num, per-component spec): spec[i] is None (no write), 'v' (write), '0' or '1' (write constant)."""
    m = DST_RE.match(text.strip())
    if not m:
        raise ValueError('dest: ' + text)
    _, rnum, onum, mask = m.groups()
    kind, num = ('r', int(rnum)) if rnum is not None else ('o', int(onum))
    if mask is None:
        spec = ['v'] * 4
    else:
        mask = (mask + '____')[:4]
        spec = [None if ch == '_' else ch if ch in '01' else 'v' for ch in mask]
        if kind == 'r' and all(ch == '_' for ch in mask):
            spec = [None] * 4
    return kind, num, spec, (mask if mask is not None else 'xyzw')


LINE_RE = re.compile(r'^\s*(?:/\*[^*]*\*/)?\s*(\+)?\s*(\((!?)p0\))?\s*([a-z_0-9A-Z]+)\s*(.*?)\s*(//.*)?$')


def parse(text):
    """-> list of items: ('alu', vector op or None, scalar op or None), ('fetch', ...), ('loop', n), ('endloop',)."""
    items = []
    for line in text.splitlines():
        if not line.strip() or line.lstrip().startswith('//'):
            continue
        m = LINE_RE.match(line)
        if not m:
            raise ValueError('line: ' + line)
        plus, pred, notp, op, args, _ = m.groups()
        predicate = None if not pred else (False if notp else True)
        args = [a.strip() for a in args.split(',')] if args else []
        if op in ('exec', 'exece', 'alloc', 'cnop', 'serialize', 'nop'):
            continue
        if op == 'label':
            items.append(('label', args[0]))
            continue
        if op == 'jmp':
            if predicate is None:
                raise ValueError('unconditional jmp not supported: ' + line)
            items.append(('jmp', predicate, args[0]))
            continue
        if op == 'loop':
            items.append(('loop', int(args[0][1:])))
            continue
        if op == 'endloop':
            items.append(('endloop',))
            continue
        if op.startswith('tfetch'):
            if op != 'tfetch2D':
                raise ValueError('fetch: ' + line)
            extra = [a for a in args[3:] if a != 'FetchValidOnly=false']   # helper pixels only
            if extra:
                raise ValueError('fetch modifiers not supported: ' + line)
            items.append(('fetch', predicate, args[0], args[1], int(args[2][2:])))
            continue
        ins = dict(op=op, pred=predicate, dst=args[0], srcs=args[1:])
        if plus:
            last = items[-1]
            assert last[0] == 'alu' and last[2] is None, line
            items[-1] = ('alu', last[1], ins)
        elif op in SCALAR_OPS:
            items.append(('alu', None, ins))
        else:
            items.append(('alu', ins, None))
    return items


VECTOR_OPS = {'add', 'mul', 'mad', 'max', 'min', 'dp3', 'dp4', 'dp2add', 'cndeq', 'cndge', 'cndgt', 'sgt', 'sge',
              'seq', 'sne', 'frc', 'trunc', 'floor', 'setp_eq_push', 'setp_ne_push', 'setp_gt_push', 'setp_ge_push'}
SCALAR_OPS = {'adds', 'adds_prev', 'muls', 'muls_prev', 'maxs', 'mins', 'subs', 'subs_prev', 'addsc', 'mulsc',
              'subsc', 'sqrt', 'rcp', 'rsq', 'sgts', 'sges', 'seqs', 'snes', 'truncs', 'frcs', 'floors', 'setp_gt',
              'setp_ne', 'setp_eq', 'setp_ge', 'setp_inv', 'movs'}


# ---------------------------------------------------------------- translation
def translate(text, literals, loop_counts, ctab_bytes, samplers):
    items = parse(text)
    a = Asm()
    used_temps = set()
    lit_regs = {}

    def const_reg(n):
        if n >= 252:
            lit_regs[n] = LIT_BASE + n - 252
            return LIT_BASE + n - 252
        if n >= LIT_BASE - 1:
            raise ValueError(f'parameter register c{n} collides with the literal/helper area')
        return n

    for it in items:
        if it[0] == 'alu':
            for ins in it[1:]:
                if ins:
                    for s in ins['srcs']:
                        mm = re.search(r'r(?:_abs\[)?(\d+)', s)
                        if mm and not s.lstrip('-').startswith('c'):
                            used_temps.add(int(mm.group(1)))
                    if ins['dst'].startswith('r'):
                        used_temps.add(int(re.match(r'r(\d+)', ins['dst']).group(1)))
        elif it[0] == 'fetch':
            used_temps.add(int(re.match(r'r(\d+)', it[2]).group(1)))
    if max(used_temps | {0}) >= VEC:
        raise ValueError('too many temps')

    # header: CTAB comment, then declarations and definitions
    body = Asm()

    # translation of instructions into `body`
    def cmp_sel(d, cond_ge0, if_ge, if_lt):
        body.ins('cmp', d, cond_ge0, if_ge, if_lt)

    def eq0(d_num, x):
        """T(d_num) = (x == 0) ? 1 : 0, per component."""
        body.ins('cmp', dst(RT_TEMP, d_num), x, H(1), H(0))
        body.ins('cmp', dst(RT_TEMP, d_num), x.neg(), T(d_num), H(0))

    def gt0(d_num, x):
        body.ins('cmp', dst(RT_TEMP, d_num), x.neg(), H(0), H(1))

    region = {'label': None}      # inside a forward jmp: writes gated by ACT (1 = run)

    def gate(predicate, reg):
        """None if the write is unconditional, else a Src g in {0, 1} (1 = write), computed into `reg` now."""
        if predicate is None and region['label'] is None:
            return None
        if predicate is None:
            return T(ACT, 'xxxx')
        if predicate:
            body.ins('mov', dst(RT_TEMP, reg), T(PRED, 'xxxx'))
        else:
            body.ins('add', dst(RT_TEMP, reg), H(1), T(PRED, 'xxxx').neg())
        if region['label'] is not None:
            body.ins('mul', dst(RT_TEMP, reg), T(reg), T(ACT, 'xxxx'))
        return T(reg, 'xxxx')

    def write(kind, num, spec, value, g):
        """Writes `value` (a Src, all four components meaningful) into the masked components of the destination,
        through a select when the write is gated (g = 1 writes)."""
        reg = OUT if kind == 'o' else num
        vals = [i for i, s in enumerate(spec) if s == 'v']
        consts = [(i, s) for i, s in enumerate(spec) if s in ('0', '1')]
        groups = []
        if vals:
            groups.append((''.join(COMP[i] for i in vals), value))
        for i, s in consts:
            groups.append((COMP[i], H(0 if s == '0' else 1)))
        for mask, src in groups:
            if g is None:
                body.ins('mov', dst(RT_TEMP, reg, mask), src)
            else:
                body.ins('cmp', dst(RT_TEMP, reg, mask), g.neg(), T(reg), src)   # g == 0 keeps the old value

    def set_state(reg, value, g):
        if g is None:
            body.ins('mov', dst(RT_TEMP, reg), value)
        else:
            body.ins('cmp', dst(RT_TEMP, T3), g.neg(), T(reg), value)
            body.ins('mov', dst(RT_TEMP, reg), T(T3))

    def vector(ins):
        op = ins['op']
        s = [parse_src(x, const_reg) for x in ins['srcs']]
        d = dst(RT_TEMP, VEC)
        newpred = None
        if op in ('add', 'mul', 'max', 'min', 'dp3', 'dp4'):
            body.ins(op, d, s[0], s[1])
        elif op == 'mad':
            body.ins('mad', d, s[0], s[1], s[2])
        elif op == 'dp2add':
            body.ins('dp2add', dst(RT_TEMP, VEC, 'x'), s[0], s[1], s[2].rep(0))
            body.ins('mov', d, T(VEC, 'xxxx'))
        elif op == 'cndge':
            body.ins('cmp', d, s[0], s[1], s[2])
        elif op == 'cndgt':
            body.ins('cmp', d, s[0].neg(), s[2], s[1])
        elif op == 'cndeq':
            body.ins('cmp', dst(RT_TEMP, T1), s[0], s[1], s[2])
            body.ins('cmp', d, s[0].neg(), T(T1), s[2])
        elif op in ('sgt', 'sge', 'seq', 'sne'):
            body.ins('add', dst(RT_TEMP, T1), s[0], s[1].neg())
            if op == 'sgt':
                gt0(VEC, T(T1))
            elif op == 'sge':
                body.ins('cmp', d, T(T1), H(1), H(0))
            else:
                eq0(VEC, T(T1))
                if op == 'sne':
                    body.ins('add', d, H(1), T(VEC).neg())
        elif op == 'frc':
            body.ins('frc', d, s[0])
        elif op in ('floor', 'trunc'):
            body.ins('frc', dst(RT_TEMP, T1), s[0])
            body.ins('add', dst(RT_TEMP, T1), s[0], T(T1).neg())          # floor(x)
            if op == 'floor':
                body.ins('mov', d, T(T1))
            else:
                body.ins('frc', dst(RT_TEMP, T2), s[0].neg())
                body.ins('add', dst(RT_TEMP, T2), s[0], T(T2))            # -floor(-x)
                body.ins('cmp', d, s[0], T(T1), T(T2))
        elif op.startswith('setp_') and op.endswith('_push'):
            kind = op[5:7]
            eq0(T1, s[0])                                                  # s0 == 0
            if kind == 'eq':
                eq0(T2, s[1])
            elif kind == 'ne':
                eq0(T2, s[1])
                body.ins('add', dst(RT_TEMP, T2), H(1), T(T2).neg())
            elif kind == 'gt':
                gt0(T2, s[1])
            else:
                body.ins('cmp', dst(RT_TEMP, T2), s[1], H(1), H(0))
            body.ins('mul', dst(RT_TEMP, T1), T(T1), T(T2))               # both, per component
            body.ins('add', dst(RT_TEMP, T2), s[0].rep(0), H(1))          # src0.x + 1
            body.ins('mad', d, T(T1, 'xxxx').neg(), T(T2), T(T2))         # x-test ? 0 : src0.x + 1
            newpred = T(T1, 'wwww')
        else:
            raise ValueError('vector op ' + op)
        return T(VEC), newpred

    def scalar(ins, ps_src):
        op = ins['op']
        s = [parse_src(x, const_reg) for x in ins['srcs']]
        d = dst(RT_TEMP, SCA)
        newpred = None

        def ab(src):
            c = src.scalar_comps
            return src.rep(0), Src(src.rtype, src.num, (c[1] if len(c) > 1 else c[0]) * 4, src.mod)
        if op in ('adds', 'muls', 'maxs', 'mins', 'subs'):
            x, y = ab(s[0])
            if op == 'subs':
                body.ins('add', d, x, y.neg())
            else:
                body.ins({'adds': 'add', 'muls': 'mul', 'maxs': 'max', 'mins': 'min'}[op], d, x, y)
        elif op in ('adds_prev', 'muls_prev', 'subs_prev'):
            x = s[0].rep(0)
            if op == 'subs_prev':
                body.ins('add', d, x, ps_src.neg())
            else:
                body.ins('add' if op == 'adds_prev' else 'mul', d, x, ps_src)
        elif op in ('addsc', 'mulsc', 'subsc'):
            x, y = s[0].rep(0), s[1].rep(0)
            if op == 'subsc':
                body.ins('add', d, x, y.neg())
            else:
                body.ins('add' if op == 'addsc' else 'mul', d, x, y)
        elif op == 'movs':
            body.ins('mov', d, s[0].rep(0))
        elif op == 'rcp':
            body.ins('rcp', d, s[0].rep(0))
        elif op == 'rsq':
            body.ins('rsq', d, s[0].rep(0))
        elif op == 'sqrt':
            body.ins('rsq', dst(RT_TEMP, T1), s[0].rep(0))
            body.ins('rcp', d, T(T1, 'xxxx'))
        elif op in ('sgts', 'sges', 'seqs', 'snes'):
            x = s[0].rep(0)
            if op == 'sgts':
                gt0(SCA, x)
            elif op == 'sges':
                body.ins('cmp', d, x, H(1), H(0))
            else:
                eq0(SCA, x)
                if op == 'snes':
                    body.ins('add', d, H(1), T(SCA).neg())
        elif op in ('frcs', 'truncs', 'floors'):
            x = s[0].rep(0)
            if op == 'frcs':
                body.ins('frc', d, x)
            else:
                body.ins('frc', dst(RT_TEMP, T1), x)
                body.ins('add', dst(RT_TEMP, T1), x, T(T1).neg())
                if op == 'floors':
                    body.ins('mov', d, T(T1))
                else:
                    body.ins('frc', dst(RT_TEMP, T2), x.neg())
                    body.ins('add', dst(RT_TEMP, T2), x, T(T2))
                    body.ins('cmp', d, x, T(T1), T(T2))
        elif op in ('setp_gt', 'setp_ne', 'setp_eq', 'setp_ge', 'setp_inv'):
            x = s[0].rep(0)
            if op == 'setp_gt':
                gt0(T1, x)
            elif op == 'setp_ge':
                body.ins('cmp', dst(RT_TEMP, T1), x, H(1), H(0))
            elif op == 'setp_eq':
                eq0(T1, x)
            elif op == 'setp_ne':
                eq0(T1, x)
                body.ins('add', dst(RT_TEMP, T1), H(1), T(T1).neg())
            if op != 'setp_inv':
                body.ins('add', d, H(1), T(T1).neg())                      # p ? 0 : 1
            else:
                body.ins('add', dst(RT_TEMP, T2), x, H(3))                 # a - 1
                eq0(T1, T(T2))                                             # p = (a == 1)
                eq0(T2, x)                                                 # a == 0
                body.ins('cmp', dst(RT_TEMP, T2), T(T2).neg(), x, H(1))    # a == 0 ? 1 : a
                body.ins('cmp', d, T(T1).neg(), T(T2), H(0))               # p ? 0 : that
            newpred = T(T1, 'xxxx')
        else:
            raise ValueError('scalar op ' + op)
        return T(SCA, 'xxxx'), newpred

    def alu(vins, sins):
        vval = vpred = sval = spred = None
        if vins:
            vval, vpred = vector(vins)
        if sins:
            sval, spred = scalar(sins, T(PS, 'xxxx'))
        vg = gate(vins['pred'], GATE_A) if vins else None
        sg = gate(sins['pred'], GATE_B) if sins else None
        if vins:
            kind, num, spec, _ = parse_dst(vins['dst'])
            write(kind, num, spec, vval, vg)
            if vpred is not None:
                set_state(PRED, vpred, vg)
        if sins:
            kind, num, spec, _ = parse_dst(sins['dst'])
            write(kind, num, spec, sval, sg)
            set_state(PS, sval, sg)
            if spred is not None:
                set_state(PRED, spred, sg)

    loops = []
    for it in items:
        if it[0] == 'alu':
            alu(it[1], it[2])
        elif it[0] == 'fetch':
            _, predicate, d_text, coord_text, tf = it
            coord = parse_src(coord_text, const_reg)
            body.ins('tex', dst(RT_TEMP, FETCH), coord, Src(RT_SAMPLER, tf))
            g = gate(predicate, GATE_A)
            kind, num, spec, mask = parse_dst(d_text)
            for i, ch in enumerate(mask):
                if ch == '_':
                    continue
                one = ['_'] * 4
                one[i] = 'v' if ch in COMP else ch
                spec1 = [None if x == '_' else x for x in one]
                write(kind, num, spec1, T(FETCH, ch * 4) if ch in COMP else H(0), g)
        elif it[0] == 'loop':
            i = len(loops)
            loops.append(loop_counts[it[1]])
            body.ins('rep', None, Src(RT_CONSTINT, i, 'xyzw'))
        elif it[0] == 'endloop':
            body.raw('endrep', [])
        elif it[0] == 'jmp':
            # forward jump taken when the predicate test holds: the code up to the label runs when it does not
            if region['label'] is not None:
                raise ValueError('nested jmp not supported')
            _, jpred, label = it
            if jpred:
                body.ins('add', dst(RT_TEMP, ACT), H(1), T(PRED, 'xxxx').neg())
            else:
                body.ins('mov', dst(RT_TEMP, ACT), T(PRED, 'xxxx'))
            region['label'] = label
        elif it[0] == 'label':
            if region['label'] == it[1]:
                region['label'] = None
    body.ins('mov', dst(RT_COLOROUT, 0), T(OUT))

    # assemble: version, CTAB, dcls, defs, init, body, end
    out = [0xFFFF0300]
    ct = b'CTAB' + ctab_bytes
    ct += b'\0' * (-len(ct) % 4)
    out += [0xFFFE | ((len(ct) // 4) << 16)] + list(struct.unpack(f'<{len(ct) // 4}I', ct))
    head = Asm()
    head.raw('dcl', [0x80000000 | 5, dst(RT_INPUT, 0)])                     # dcl_texcoord0 v0
    for sm in samplers:
        head.raw('dcl', [0x80000000 | (2 << 27), dst(RT_SAMPLER, sm)])       # dcl_2d s<n>
    f = lambda v: struct.unpack('<I', struct.pack('<f', v))[0]
    head.raw('defn', [dst(RT_CONST, HELP)] + [f(0.0), f(1.0), f(0.5), f(-1.0)])
    for n in sorted(lit_regs):
        k = n - 252
        head.raw('defn', [dst(RT_CONST, lit_regs[n])] + [f(v) for v in literals[4 * k: 4 * k + 4]])
    for i, cnt in enumerate(loops):
        head.raw('defi', [dst(RT_CONSTINT, i), cnt, 0, 0, 0])
    for r in sorted(used_temps | {PS, PRED, OUT, ACT}):
        head.ins('mov', dst(RT_TEMP, r), H(0))
    head.ins('mov', dst(RT_TEMP, 0), Src(RT_INPUT, 0))
    out += head.tokens + body.tokens + [0x0000FFFF]
    return struct.pack(f'<{len(out)}I', *out)
