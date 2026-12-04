#!/usr/bin/env python3
"""PL2CS library generator.

Reads MultiCharts PowerLanguage function files (one <Name>.txt per function, from the user's own
MultiCharts installation; they are NOT part of this repository) and writes one C# class per
function into src/PL2CS.Runtime/Lib/Generated/. The generated code is a mechanical port: it keeps
the function's behaviour (per-call-site state, series history, numericref outputs, nested calls)
and contains no source text or comments from the input files.

Usage:  python3 tools/libgen/libgen.py <functions-dir> [<out-dir>]
"""
import glob
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import plparse
from words import WORDS, PRICE, DEFAULT_WORDS


class GenError(Exception):
    pass


def num_lit(text):
    v = float(text)
    if v == int(v) and abs(v) < 1e15:
        return f'{int(v)}.0'
    return repr(v)


def cs_str(s):
    return '"' + s.replace('\\', '\\\\').replace('"', '\\"').replace('\n', '\\n').replace('\r', '') + '"'


def ident(name):
    return re.sub(r'[^A-Za-z0-9_]', '_', name.lower())


INPUT_KINDS = {
    'numericsimple': ('num', 'simple'), 'numericseries': ('num', 'series'), 'numeric': ('num', 'series'),
    'numericref': ('num', 'ref'), 'numericarrayref': ('num', 'array'), 'numericarray': ('num', 'array'),
    'truefalsesimple': ('bool', 'simple'), 'truefalseseries': ('bool', 'series'), 'truefalse': ('bool', 'series'),
    'stringsimple': ('str', 'simple'), 'string': ('str', 'simple'), 'stringseries': ('str', 'simple'),
}


class Sym:
    def __init__(self, name, kind, typ, **kw):
        self.name = name
        self.kind = kind      # input | var | array | const | self | dim
        self.typ = typ        # num | bool | str
        self.mode = kw.get('mode')      # input mode: simple | series | ref | array
        self.init = kw.get('init')
        self.dims = kw.get('dims')
        self.ibp = kw.get('ibp', False)
        self.isint = kw.get('isint', False)
        self.of_array = kw.get('of_array')
        self.dim_index = kw.get('dim_index')
        self.cs = kw.get('cs')


class Fn:
    def __init__(self, name, decls, body):
        self.name = name
        self.lname = name.lower()
        self.cls = 'F_' + re.sub(r'[^A-Za-z0-9_]', '_', name)
        self.body = body
        self.inputs = []
        self.syms = {}
        self.rettype = 'num'
        self.is_series = False
        self.calls = set()
        self.words = set()
        self.decls = []
        collect_decls(body, self.decls)
        self._build()

    def _build(self):
        for kind, items in self.decls:
            for it in items:
                n = it['name']
                ln = n.lower()
                if kind == 'inputs':
                    k = it['kind']
                    if k not in INPUT_KINDS:
                        raise GenError(f'{self.name}: unknown input kind {k}')
                    typ, mode = INPUT_KINDS[k]
                    if it.get('ctype') in ('bool', 'truefalse'):
                        typ = 'bool'
                    s = Sym(n, 'input', typ, mode=mode, isint=it.get('ctype') == 'int', dims=it.get('dims'), cs='p_' + ident(n))
                    self.inputs.append(s)
                    self.syms[ln] = s
                    for di, d in enumerate(it.get('dims') or []):
                        self.syms[d.lower()] = Sym(d, 'dim', 'num', of_array=s, dim_index=di)
                elif kind == 'consts':
                    self.syms[ln] = Sym(n, 'const', None, init=it['init'], cs='k_' + ident(n))
                elif it.get('array'):
                    self.syms[ln] = Sym(n, 'array', 'num', init=it['init'], dims=it['dims'], ibp=it['ibp'], cs='arr_' + ident(n))
                else:
                    ct = it.get('ctype')
                    self.syms[ln] = Sym(n, 'var', None, init=it['init'], ibp=it['ibp'], isint=ct in ('int', 'long'),
                                        cs='v_' + ident(n), ctype=ct)
                    self.syms[ln].ctype = ct
        self.syms[self.lname] = Sym(self.name, 'self', 'num', cs='_self')

    def sym(self, lname):
        s = self.syms.get(lname)
        if s is not None:
            return s
        m = re.fullmatch(r'(value|condition)(\d{1,2})', lname)
        if m:
            s = Sym(lname, 'var', 'num' if m.group(1) == 'value' else 'bool', init=None, cs='v_' + lname)
            s.implicit = True
            self.syms[lname] = s
            return s
        return None


def collect_decls(node, out):
    if isinstance(node, list):
        for x in node:
            collect_decls(x, out)
    elif isinstance(node, tuple) and node:
        if node[0] == 'decl':
            out.append(node[1])
            return
        for x in node[1:]:
            if isinstance(x, (list, tuple)):
                collect_decls(x, out)


class Library:
    def __init__(self, srcdir):
        self.fns = {}
        for f in sorted(glob.glob(os.path.join(srcdir, '*.txt'))):
            name = os.path.basename(f)[:-4]
            src = open(f, encoding='utf-8', errors='replace').read()
            decls, body = plparse.parse(src)
            fn = Fn(name, decls, body)
            self.fns[fn.lname] = fn
        self._infer_var_types()
        self._infer()

    PURE_HOST = {'BarInterval', 'BarType', 'BigPointValue', 'CurrentBar', 'DataCompression', 'MinMove', 'PriceScale', 'MaxBarsBack', 'ExecOffset'}

    def pure_fn(self, fn, seen=None):
        """A non-series function that reads only prices and its arguments: it can be evaluated on any earlier bar."""
        memo = getattr(self, '_pure', None)
        if memo is None:
            memo = self._pure = {}
        if fn.lname in memo:
            return memo[fn.lname]
        seen = set() if seen is None else seen
        if fn.lname in seen:
            return False
        seen.add(fn.lname)
        ok = not fn.is_series
        if ok:
            for w in fn.words:
                spec = WORDS.get(w)
                if spec is None:
                    continue
                if any(m not in self.PURE_HOST for m in re.findall(r'H\.(\w+)', str(spec[1] if isinstance(spec, tuple) else spec))):
                    ok = False
                    break
        if ok:
            ok = all(self.pure_fn(self.fns[c], seen) for c in fn.calls)
        memo[fn.lname] = ok
        return ok

    # ---------------- type inference
    def _infer_var_types(self):
        for fn in self.fns.values():
            for s in list(fn.syms.values()):
                if s.kind == 'var' and s.typ is None:
                    ct = getattr(s, 'ctype', None)
                    if ct in ('bool', 'truefalse'):
                        s.typ = 'bool'
                    elif ct == 'string':
                        s.typ = 'str'
                    elif ct in ('int', 'long', 'double', 'float', 'numeric'):
                        s.typ = 'num'
                    elif s.init is None:
                        s.typ = 'num'
                    else:
                        s.typ = None
                if s.kind == 'const':
                    s.typ = None

    def _infer(self):
        changed = True
        rounds = 0
        while changed and rounds < 30:
            changed = False
            rounds += 1
            for fn in self.fns.values():
                for s in list(fn.syms.values()):
                    if s.kind in ('var', 'const') and s.typ is None:
                        t = self.etype(fn, s.init) if s.init is not None else 'num'
                        if t:
                            s.typ = t
                            changed = True
                t = self._ret_type(fn)
                if t and t != fn.rettype:
                    fn.rettype = t
                    fn.syms[fn.lname].typ = t
                    changed = True
        for fn in self.fns.values():
            for s in fn.syms.values():
                if s.typ is None:
                    s.typ = 'num'
        # series classification
        for fn in self.fns.values():
            fn.is_series = self._uses_history(fn, fn.body)
            fn.calls = set()
            self._calls(fn, fn.body, fn.calls)
            for kind, items in fn.decls:
                for it in items:
                    if it.get('init') is not None:
                        self._calls(fn, it['init'], fn.calls)
                    for d in it.get('dims') or []:
                        if not isinstance(d, str):
                            self._calls(fn, d, fn.calls)
        changed = True
        while changed:
            changed = False
            for fn in self.fns.values():
                if not fn.is_series and any(self.fns[c].is_series for c in fn.calls if c in self.fns):
                    fn.is_series = True
                    changed = True

    def _ret_type(self, fn):
        types = []
        def walk(n):
            if isinstance(n, list):
                for x in n:
                    walk(x)
            elif isinstance(n, tuple) and n:
                if n[0] == 'assign':
                    tgt = n[1]
                    if tgt[0] == 'name' and tgt[1].lower() == fn.lname:
                        types.append(self.etype(fn, n[2]))
                    elif tgt[0] == 'index' and tgt[1][0] == 'name' and tgt[1][1].lower() == fn.lname:
                        types.append(self.etype(fn, n[2]))
                for x in n[1:]:
                    if isinstance(x, (list, tuple)):
                        walk(x)
        walk(fn.body)
        types = [t for t in types if t]
        if not types:
            return None
        for t in ('str', 'bool'):
            if all(x == t for x in types):
                return t
        return 'num'

    def _uses_history(self, fn, node):
        found = False
        def walk(n):
            nonlocal found
            if found:
                return
            if isinstance(n, list):
                for x in n:
                    walk(x)
            elif isinstance(n, tuple) and n:
                if n[0] == 'index' and n[1][0] == 'name':
                    s = fn.sym(n[1][1].lower())
                    if s is not None and s.kind in ('var', 'self'):
                        idx = n[2][0]
                        if not (idx[0] == 'num' and float(idx[1]) == 0):
                            found = True
                            return
                for x in n[1:]:
                    if isinstance(x, (list, tuple)):
                        walk(x)
        walk(node)
        return found

    def _calls(self, fn, node, out):
        if isinstance(node, list):
            for x in node:
                self._calls(fn, x, out)
        elif isinstance(node, tuple) and node:
            if node[0] in ('call', 'name'):
                ln = node[1].lower()
                if fn.sym(ln) is None and ln in self.fns:
                    out.add(ln)
                elif fn.sym(ln) is None and ln in WORDS:
                    fn.words.add(ln)
            for x in node[1:]:
                if isinstance(x, (list, tuple)):
                    self._calls(fn, x, out)

    def etype(self, fn, e):
        k = e[0]
        if k == 'num':
            return 'num'
        if k == 'str':
            return 'str'
        if k == 'bool':
            return 'bool'
        if k == 'fmt':
            return 'str'
        if k == 'not':
            return 'bool'
        if k == 'neg':
            return 'num'
        if k == 'bin':
            op = e[1]
            if op in ('and', 'or', '=', '<>', '<', '>', '<=', '>='):
                return 'bool'
            if op == '+':
                a, b = self.etype(fn, e[2]), self.etype(fn, e[3])
                if 'str' in (a, b):
                    return 'str'
                if a is None or b is None:
                    return None
            return 'num'
        if k == 'stream':
            return self.etype(fn, e[1])
        if k == 'index':
            return self.etype(fn, e[1])
        if k in ('name', 'call'):
            ln = e[1].lower()
            s = fn.sym(ln)
            if s is not None and k == 'name':
                if s.kind == 'dim':
                    return 'num'
                return s.typ
            if s is not None and s.kind == 'array':
                return 'num'
            if ln in PRICE:
                return 'num'
            if ln in self.fns:
                return self.fns[ln].rettype
            if ln in WORDS:
                return WORDS[ln][2] if WORDS[ln][2] != 'any' else 'str'
            return None
        return None


# ---------------------------------------------------------------- code generation

class Emitter:
    def __init__(self, lib, fn):
        self.lib = lib
        self.fn = fn
        self.sites = []          # (index, callee Fn, method code)
        self.fields = []
        self.argbufs = []
        self.nonce = 0
        self.lines = []
        self.flush_sites = []
        self.pureseries = []
        self.shifts = []
        self.shift_children = []

    def new_id(self):
        self.nonce += 1
        return self.nonce

    # ---- coercions
    @staticmethod
    def conv(code, typ, want):
        if typ == want or want == 'any':
            return code
        if want == 'num' and typ == 'bool':
            return f'B({code})'
        if want == 'bool' and typ == 'num':
            return f'(({code}) != 0)'
        if want == 'str' and typ == 'num':
            return f'W.Fmt({code})'
        if want == 'str' and typ == 'bool':
            return f'W.Fmt({code})'
        if want == 'num' and typ == 'str':
            return f'W.StrToNum({code})'
        raise GenError(f'{self_name()}: cannot convert {typ} to {want}')

    def ex(self, e, want=None, stream='1'):
        code, typ = self.expr(e, stream)
        if want is None:
            return code, typ
        return self.conv(code, typ, want), want

    def exw(self, e, want, stream='1'):
        return self.ex(e, want, stream)[0]

    def stream_code(self, s, stream):
        if s[0] == 'num':
            return str(int(float(s[1])))
        return f'(int)({self.exw(s, "num", stream)})'

    def expr(self, e, stream='1'):
        k = e[0]
        fn = self.fn
        if k == '__k':
            return '__k', 'num'
        if k == '__code':
            return e[1], 'num'
        if k == 'num':
            return num_lit(e[1]), 'num'
        if k == 'str':
            return cs_str(e[1]), 'str'
        if k == 'bool':
            return ('true' if e[1] else 'false'), 'bool'
        if k == 'neg':
            return f'(-{self.exw(e[1], "num", stream)})', 'num'
        if k == 'not':
            return f'(!{self.exw(e[1], "bool", stream)})', 'bool'
        if k == 'fmt':
            v, t = self.ex(e[1], None, stream)
            fm = [self.exw(x, 'num', stream) for x in e[2]]
            if t == 'num':
                return f'W.Fmt({v}, {", ".join(fm)})', 'str'
            return f'W.Fmt({v})', 'str'
        if k == 'stream':
            return self.expr(e[1], self.stream_code(e[2], stream))
        if k == 'bin':
            return self.binary(e, stream)
        if k == 'index':
            return self.index(e, stream)
        if k == 'name':
            return self.name(e[1], stream)
        if k == 'call':
            return self.call(e, stream)
        raise GenError(f'{fn.name}: unsupported expression {k}')

    def binary(self, e, stream):
        op, a, b = e[1], e[2], e[3]
        if op in ('and', 'or'):
            x = self.exw(a, 'bool', stream)
            y = self.exw(b, 'bool', stream)
            return f'({x} {"&&" if op == "and" else "||"} {y})', 'bool'
        ca, ta = self.ex(a, None, stream)
        cb, tb = self.ex(b, None, stream)
        if op in ('=', '<>'):
            cop = '==' if op == '=' else '!='
            if ta == 'str' or tb == 'str':
                return f'(string.Equals({self.conv(ca, ta, "str")}, {self.conv(cb, tb, "str")}){"" if op == "=" else " == false"})', 'bool'
            if ta == 'bool' and tb == 'bool':
                return f'({ca} {cop} {cb})', 'bool'
            return f'({self.conv(ca, ta, "num")} {cop} {self.conv(cb, tb, "num")})', 'bool'
        if op in ('<', '>', '<=', '>='):
            if ta == 'str' and tb == 'str':
                return f'(string.CompareOrdinal({ca}, {cb}) {op} 0)', 'bool'
            return f'({self.conv(ca, ta, "num")} {op} {self.conv(cb, tb, "num")})', 'bool'
        if op == '+' and ('str' in (ta, tb)):
            return f'({self.conv(ca, ta, "str")} + {self.conv(cb, tb, "str")})', 'str'
        if op in ('+', '-', '*', '/'):
            return f'({self.conv(ca, ta, "num")} {op} {self.conv(cb, tb, "num")})', 'num'
        raise GenError(f'{self.fn.name}: operator {op}')

    def price(self, field, stream, ago='0'):
        return f'H.P(PF.{field}, {stream}, {ago})'

    def name(self, n, stream):
        fn = self.fn
        ln = n.lower()
        s = fn.sym(ln)
        if s is not None:
            return self.sym_value(s), s.typ if s.kind != 'dim' else 'num'
        if ln in PRICE:
            return self.price(PRICE[ln], stream), 'num'
        if ln in self.lib.fns:
            return self.site_call(self.lib.fns[ln], [], stream)
        if ln in WORDS:
            return self.word(ln, [], stream)
        raise GenError(f'{fn.name}: unknown name {n}')

    def sym_value(self, s):
        if s.kind == 'input':
            if s.mode == 'simple':
                return s.cs
            if s.mode == 'series':
                return f'{s.cs}[0]'
            if s.mode == 'ref':
                return f'{s.cs}.Value'
            raise GenError(f'{self.fn.name}: array input {s.name} used as a value')
        if s.kind in ('var', 'self'):
            return f'{s.cs}.Value'
        if s.kind == 'const':
            return s.cs
        if s.kind == 'dim':
            return f'(double){s.of_array.cs}.Upper({s.dim_index})'
        raise GenError(f'{self.fn.name}: {s.name} ({s.kind}) used as a value')

    def ago(self, idx, stream):
        return f'(int)({self.exw(idx, "num", stream)})'

    def index(self, e, stream):
        tgt, idx = e[1], e[2]
        fn = self.fn
        if tgt[0] == 'stream':
            return self.index(('index', tgt[1], idx), self.stream_code(tgt[2], stream))
        if tgt[0] == 'name':
            ln = tgt[1].lower()
            s = fn.sym(ln)
            if s is not None:
                if s.kind == 'array' or (s.kind == 'input' and s.mode == 'array'):
                    ix = ', '.join(self.exw(i, 'num', stream) for i in idx)
                    return f'{s.cs}[{ix}]', 'num'
                if len(idx) != 1:
                    raise GenError(f'{fn.name}: multi-index on {s.name}')
                ago = self.ago(idx[0], stream)
                if s.kind == 'input':
                    if s.mode == 'series':
                        return f'{s.cs}[{ago}]', s.typ
                    if s.mode == 'ref' and s.typ == 'num':
                        # a numericref bound to a caller variable reads that variable's history
                        return f'RH({s.cs}, {ago})', 'num'
                    if s.mode in ('simple', 'ref'):
                        return self.sym_value(s), s.typ
                if s.kind in ('var', 'self'):
                    return f'{s.cs}[{ago}]', s.typ
                if s.kind in ('const', 'dim'):
                    return self.sym_value(s), 'num'
            if ln in PRICE:
                return self.price(PRICE[ln], stream, self.ago(idx[0], stream)), 'num'
            if ln in self.lib.fns:
                if stream == '1' and self.pure_ext(('call', tgt[1], [])):
                    return f'{self.shift_series(("call", tgt[1], []), None)}[{self.ago(idx[0], stream)}]', 'num'
                return self.site_call(self.lib.fns[ln], [], stream, ago=self.ago(idx[0], stream))
            if ln in WORDS:
                spec = WORDS[ln]
                if ln in ('currentbar', 'barnumber'):
                    return f'(H.CurrentBar({stream}) - {self.ago(idx[0], stream)})', 'num'
                if ln == 'marketposition':
                    return f'H.MarketPosition({self.ago(idx[0], stream)})', 'num'
                return self.word(ln, [], stream)
            raise GenError(f'{fn.name}: cannot index {tgt[1]}')
        if tgt[0] == 'call':
            ln = tgt[1].lower()
            if ln in self.lib.fns and stream == '1' and fn.sym(ln) is None and self.pure_ext(tgt):
                # value of a price-only function k bars ago: evaluated on that bar
                return f'{self.shift_series(tgt, None)}[{self.ago(idx[0], stream)}]', 'num'
            if ln in self.lib.fns:
                return self.site_call(self.lib.fns[ln], tgt[2], stream, ago=self.ago(idx[0], stream))
        if len(idx) == 1 and tgt[0] in ('bin', 'neg', 'not', 'call'):
            return self.expr(self.displace(tgt, idx[0]), stream)
        raise GenError(f'{fn.name}: unsupported index target {tgt[0]}')

    PURE_WORDS = {'absvalue', 'intportion', 'fracportion', 'mod', 'round', 'sign', 'square', 'squareroot', 'power',
                  'log', 'expvalue', 'ceiling', 'floor', 'neg', 'maxlist', 'minlist', 'sine', 'cosine', 'tangent', 'arctangent'}

    def pure(self, e):
        """True for an expression of prices, literals and simple inputs only (it can be evaluated on any past bar)."""
        fn = self.fn
        t = e[0]
        if t in ('num',):
            return True
        if t == 'name':
            ln = e[1].lower()
            s = fn.sym(ln)
            if s is not None:
                return (s.kind == 'input' and s.mode in ('simple', 'series') and s.typ == 'num') or s.kind in ('const', 'dim')
            return ln in PRICE and ln not in ('date', 'd', 'time', 't', 'time_s', 'datetime')
        if t == 'index' and e[1][0] == 'name' and len(e[2]) == 1:
            ln = e[1][1].lower()
            s = fn.sym(ln)
            ok = (s is not None and s.kind == 'input' and s.mode == 'series' and s.typ == 'num') or (s is None and ln in PRICE)
            return ok and self.pure(e[2][0]) and self.const_expr(e[2][0])
        if t == 'bin':
            return e[1] in ('+', '-', '*', '/') and self.pure(e[2]) and self.pure(e[3])
        if t == 'neg':
            return self.pure(e[1])
        if t == 'call':
            return e[1].lower() in self.PURE_WORDS and fn.sym(e[1].lower()) is None and all(self.pure(a) for a in e[2])
        if t == 'stream':
            return False
        return False

    def const_expr(self, e):
        if e[0] == 'num':
            return True
        if e[0] == 'name':
            s = self.fn.sym(e[1].lower())
            return s is not None and ((s.kind == 'input' and s.mode == 'simple') or s.kind in ('const', 'dim'))
        if e[0] == 'bin':
            return self.const_expr(e[2]) and self.const_expr(e[3])
        if e[0] == 'neg':
            return self.const_expr(e[1])
        return False

    def displace(self, e, k):
        """(expr)[k]: the expression evaluated k bars ago (series leaves shifted by k)."""
        fn = self.fn
        t = e[0]
        if t in ('num', 'str', 'bool'):
            return e
        if t == 'name':
            ln = e[1].lower()
            s = fn.sym(ln)
            if s is not None:
                if s.kind in ('var', 'self') or (s.kind == 'input' and s.mode in ('series', 'ref')):
                    return ('index', e, [k])
                return e
            if ln in PRICE or ln in self.lib.fns:
                return ('index', e, [k])
            return e
        if t == 'index' and e[1][0] == 'name' and len(e[2]) == 1:
            s = fn.sym(e[1][1].lower())
            if s is not None and (s.kind == 'array' or (s.kind == 'input' and s.mode == 'array')):
                return e
            return ('index', e[1], [('bin', '+', e[2][0], k)])
        if t == 'bin':
            return ('bin', e[1], self.displace(e[2], k), self.displace(e[3], k))
        if t in ('neg', 'not'):
            return (t, self.displace(e[1], k))
        if t == 'stream':
            return ('stream', self.displace(e[1], k), e[2])
        if t == 'call':
            ln = e[1].lower()
            if ln in self.lib.fns:
                return ('index', e, [k])
            return ('call', e[1], [self.displace(a, k) for a in e[2]], e[3])
        raise GenError(f'{fn.name}: cannot displace {t}')

    def call(self, e, stream):
        n, args = e[1], e[2]
        ln = n.lower()
        s = self.fn.sym(ln)
        if s is not None:
            if s.kind == 'array' or (s.kind == 'input' and s.mode == 'array'):
                return self.index(('index', ('name', n, 0), args), stream)
            raise GenError(f'{self.fn.name}: {n} is not callable')
        if ln in self.lib.fns:
            return self.site_call(self.lib.fns[ln], args, stream)
        if ln in WORDS:
            return self.word(ln, args, stream)
        if ln in PRICE:
            raise GenError(f'{self.fn.name}: price {n} called')
        raise GenError(f'{self.fn.name}: unknown function {n}')

    def word(self, ln, args, stream):
        arity, tpl, rt, ats = WORDS[ln]
        fn = self.fn
        if arity == 'name':
            if args:
                raise GenError(f'{fn.name}: {ln} takes no arguments')
            return tpl.replace('{S}', stream), rt
        if arity is not None and len(args) != arity:
            raise GenError(f'{fn.name}: {ln} expects {arity} arguments, got {len(args)}')
        codes = []
        for i, a in enumerate(args):
            at = ats[min(i, len(ats) - 1)] if ats else 'num'
            if at == 'arr':
                if a[0] != 'name':
                    raise GenError(f'{fn.name}: {ln} needs an array')
                s = fn.sym(a[1].lower())
                codes.append(s.cs)
            elif at == 'any':
                c, t = self.ex(a, None, stream)
                codes.append(c if t == 'str' else f'W.Fmt({c})')
            else:
                codes.append(self.exw(a, at, stream))
        code = tpl.replace('{*}', ', '.join(codes)).replace('{S}', stream)
        for i, c in enumerate(codes):
            code = code.replace('{' + str(i) + '}', c)
        return code, ('str' if rt == 'any' else rt)

    # ---- library calls
    def site_call(self, callee, args, stream, ago=None):
        fn = self.fn
        if len(args) != len(callee.inputs):
            raise GenError(f'{fn.name}: {callee.name} expects {len(callee.inputs)} arguments, got {len(args)}')
        sid = len(self.sites)
        self.sites.append(None)
        parts = []
        for i, (a, p) in enumerate(zip(args, callee.inputs)):
            parts.append(self.arg(a, p, sid, i, stream))
        field = f'c{sid}'
        ret = {'num': 'double', 'bool': 'bool', 'str': 'string'}[callee.rettype]
        method = f'    private {ret} S{sid}() => {field}.Call({", ".join(parts)});'
        self.sites[sid] = (sid, callee, method)
        if callee.is_series:
            self.flush_sites.append(sid)
        if ago is not None:
            return f'Hist{sid}({ago})', callee.rettype
        return f'S{sid}()', callee.rettype

    def arg(self, a, p, sid, i, stream):
        fn = self.fn
        if p.mode == 'simple':
            return self.exw(a, p.typ, stream)
        if p.mode == 'array':
            if a[0] != 'name':
                raise GenError(f'{fn.name}: array argument must be an array name')
            s = fn.sym(a[1].lower())
            if s is None or not (s.kind == 'array' or (s.kind == 'input' and s.mode == 'array')):
                raise GenError(f'{fn.name}: {a[1]} is not an array')
            return s.cs
        if p.mode == 'ref':
            return self.ref_arg(a, stream)
        # series
        st = stream
        node = a
        if node[0] == 'stream':
            st = self.stream_code(node[2], stream)
            node = node[1]
        if p.typ == 'num':
            if node[0] == 'name':
                ln = node[1].lower()
                s = fn.sym(ln)
                if s is not None:
                    if s.kind in ('var', 'self') and s.typ == 'num':
                        return s.cs
                    if s.kind == 'input' and s.mode == 'series' and s.typ == 'num':
                        return s.cs
                    if s.kind == 'input' and s.mode == 'ref' and s.typ == 'num':
                        # the variable a numericref is bound to, with its history
                        buf = f'ab{sid}_{i}'
                        self.argbufs.append(('ArgBuf', buf))
                        return f'({s.cs} as ISeries ?? {buf}.Set(H, {s.cs}.Value))'
                elif ln in PRICE:
                    return f'H.S(PF.{PRICE[ln]}, {st})'
            if node[0] == 'index' and node[1][0] == 'name' and len(node[2]) == 1:
                ln = node[1][1].lower()
                s = fn.sym(ln)
                base = None
                if s is not None and ((s.kind in ('var', 'self') and s.typ == 'num') or (s.kind == 'input' and s.mode == 'series' and s.typ == 'num')):
                    base = s.cs
                elif s is None and ln in PRICE:
                    base = f'H.S(PF.{PRICE[ln]}, {st})'
                if base is not None:
                    return f'new Shifted({base}, {self.ago(node[2][0], st)})'
            shifted = self.shifted_call(a, sid, i, stream)
            if shifted is not None:
                return shifted
            if self.pure(a):
                ps = f'ps{sid}_{i}'
                code = self.exw(self.displace(a, ('__k',)), 'num', stream)
                self.pureseries.append((ps, code))
                return ps
            buf = f'ab{sid}_{i}'
            self.argbufs.append(('ArgBuf', buf))
            return f'{buf}.Set(H, {self.exw(a, "num", stream)})'
        if p.typ == 'bool':
            if node[0] == 'name':
                s = fn.sym(node[1].lower())
                if s is not None and s.kind in ('var', 'self') and s.typ == 'bool':
                    return s.cs
                if s is not None and s.kind == 'input' and s.mode == 'series' and s.typ == 'bool':
                    return s.cs
            buf = f'ab{sid}_{i}'
            self.argbufs.append(('BArgBuf', buf))
            return f'{buf}.Set(H, {self.exw(a, "bool", stream)})'
        raise GenError(f'{fn.name}: string series argument')

    def has_call(self, e):
        if isinstance(e, tuple):
            if e and e[0] == 'call' and e[1].lower() in self.lib.fns and self.fn.sym(e[1].lower()) is None:
                return True
            return any(self.has_call(x) for x in e[1:] if isinstance(x, (tuple, list)))
        if isinstance(e, list):
            return any(self.has_call(x) for x in e)
        return False

    def pure_ext(self, e):
        """Like pure(), but price-only library functions may appear (evaluated on earlier bars through a shifted host)."""
        fn = self.fn
        if e[0] == 'call' and fn.sym(e[1].lower()) is None and e[1].lower() in self.lib.fns:
            callee = self.lib.fns[e[1].lower()]
            if not self.lib.pure_fn(callee) or callee.rettype != 'num' or len(e[2]) != len(callee.inputs):
                return False
            for p, x in zip(callee.inputs, e[2]):
                if p.typ != 'num' or p.mode not in ('simple', 'series'):
                    return False
                if p.mode == 'simple':
                    if not (self.pure_ext(x) or self.simple_value(x)):
                        return False
                elif not self.pure_ext(x):
                    return False
            return True
        if e[0] == 'bin':
            return e[1] in ('+', '-', '*', '/') and self.pure_ext(e[2]) and self.pure_ext(e[3])
        if e[0] == 'neg':
            return self.pure_ext(e[1])
        if e[0] == 'call' and e[1].lower() in self.PURE_WORDS and fn.sym(e[1].lower()) is None:
            return all(self.pure_ext(a) for a in e[2])
        return self.pure(e)

    def simple_value(self, e):
        """A value that is fixed for the bar being calculated (literals, simple inputs, consts, plain variables)."""
        if e[0] == 'num':
            return True
        if e[0] == 'name':
            s = self.fn.sym(e[1].lower())
            return s is not None and ((s.kind == 'input' and s.mode == 'simple') or s.kind in ('const', 'dim')
                                      or (s.kind == 'var' and s.typ == 'num'))
        if e[0] == 'bin':
            return e[1] in ('+', '-', '*', '/') and self.simple_value(e[2]) and self.simple_value(e[3])
        if e[0] == 'neg':
            return self.simple_value(e[1])
        return False

    def new_shift(self, parent):
        n = len(self.shifts)
        hv = f'sh{n}'
        self.shifts.append((hv, parent))
        return hv

    def shift_expr(self, e, hv):
        """Code for a pure_ext expression evaluated on the bar seen through shift host hv."""
        fn = self.fn
        t = e[0]
        if t == 'num':
            return num_lit(e[1])
        if t == 'name':
            ln = e[1].lower()
            sy = fn.sym(ln)
            if sy is None:
                return f'{hv}.P(PF.{PRICE[ln]}, 1, 0)'
            if sy.kind == 'input' and sy.mode == 'series':
                return f'{sy.cs}[{hv}.Rel]'
            return self.exw(e, 'num', '1')
        if t == 'index':
            ln = e[1][1].lower()
            sy = fn.sym(ln)
            k = self.exw(e[2][0], 'num', '1')
            if sy is None:
                return f'{hv}.P(PF.{PRICE[ln]}, 1, (int)({k}))'
            return f'{sy.cs}[{hv}.Rel + (int)({k})]'
        if t == 'bin':
            return f'({self.shift_expr(e[2], hv)} {e[1]} {self.shift_expr(e[3], hv)})'
        if t == 'neg':
            return f'(-{self.shift_expr(e[1], hv)})'
        if t == 'call' and e[1].lower() in self.lib.fns and fn.sym(e[1].lower()) is None:
            callee = self.lib.fns[e[1].lower()]
            n = len(self.shift_children)
            cp = f'cp{n}'
            self.shift_children.append((cp, callee.cls, hv))
            args = []
            for p, x in zip(callee.inputs, e[2]):
                if p.mode == 'simple':
                    args.append(self.shift_expr(x, hv) if self.pure_ext(x) else self.exw(x, 'num', '1'))
                else:
                    args.append(self.shift_series(x, hv))
            return f'{cp}.Call({", ".join(args)})'
        if t == 'call':
            # pure word (AbsValue, Square, ...): evaluate its arguments on the shifted bar
            inner = [('__code', self.shift_expr(a, hv)) for a in e[2]]
            return self.exw((t, e[1], inner), 'num', '1')
        raise GenError(f'{fn.name}: cannot shift {t}')

    def shift_series(self, x, hv):
        """A numericseries argument as seen from shift host hv."""
        fn = self.fn
        if x[0] == 'name':
            ln = x[1].lower()
            sy = fn.sym(ln)
            if sy is None and ln in PRICE:
                return f'{hv}.S(PF.{PRICE[ln]}, 1)'
            if sy is not None and sy.kind == 'input' and sy.mode == 'series':
                return f'new Shifted({sy.cs}, {hv}.Rel)'
        inner = self.new_shift(hv)
        n = len(self.pureseries)
        ps = f'pss{n}'
        self.pureseries.append((ps, f'{{ {inner}.Offset = __k; try {{ return {self.shift_expr(x, inner)}; }} finally {{ {inner}.Offset = 0; }} }}'))
        return ps

    def shifted_call(self, a, sid, i, stream):
        """A price-only expression with library calls passed as a numericseries: evaluated on earlier bars."""
        if stream != '1' or not self.has_call(a) or not self.pure_ext(a):
            return None
        return self.shift_series(a, None)

    def ref_arg(self, a, stream):
        fn = self.fn
        if a[0] == 'name':
            s = fn.sym(a[1].lower())
            if s is not None:
                if s.kind in ('var', 'self') and s.typ == 'num':
                    return s.cs
                if s.kind == 'input' and s.mode == 'ref':
                    return s.cs
                if s.kind == 'input' and s.mode == 'simple':
                    return f'new FuncRef(() => {s.cs}, x => {s.cs} = x)'
        if a[0] == 'index' and a[1][0] == 'name':
            s = fn.sym(a[1][1].lower())
            if s is not None and (s.kind == 'array' or (s.kind == 'input' and s.mode == 'array')):
                ix = [f'(int)({self.exw(i, "num", stream)})' for i in a[2]]
                return f'new ElemRef({s.cs}, {", ".join(ix)})'
            if s is not None and s.kind in ('var', 'self'):
                return s.cs
        return f'new BoxRef({self.exw(a, "num", stream)})'

    # ---- statements
    def emit(self, line, ind):
        self.lines.append('    ' * ind + line)

    def lvalue(self, t):
        fn = self.fn
        if t[0] == 'name':
            s = fn.sym(t[1].lower())
            if s is None:
                raise GenError(f'{fn.name}: assignment to unknown {t[1]}')
            if s.kind in ('var', 'self'):
                return f'{s.cs}.Value', s.typ, s.isint
            if s.kind == 'input':
                if s.mode == 'ref':
                    return f'{s.cs}.Value', s.typ, s.isint
                if s.mode == 'simple':
                    return s.cs, s.typ, s.isint
            raise GenError(f'{fn.name}: cannot assign {t[1]}')
        if t[0] == 'index' and t[1][0] == 'name':
            s = fn.sym(t[1][1].lower())
            if s is not None and (s.kind == 'array' or (s.kind == 'input' and s.mode == 'array')):
                ix = ', '.join(self.exw(i, 'num') for i in t[2])
                return f'{s.cs}[{ix}]', 'num', False
            if s is not None and s.kind in ('var', 'self') and t[2][0] == ('num', '0'):
                return f'{s.cs}.Value', s.typ, s.isint
        raise GenError(f'{fn.name}: unsupported assignment target')

    def stmt(self, s, ind):
        k = s[0]
        if k == 'decl' or k == 'empty':
            return
        if k == 'block':
            for x in s[1]:
                self.stmt(x, ind)
            return
        if k == 'assign':
            lv, typ, isint = self.lvalue(s[1])
            v = self.exw(s[2], typ)
            if isint:
                v = f'W.Truncate({v})'
            self.emit(f'{lv} = {v};', ind)
            return
        if k == 'expr':
            c, t = self.ex(s[1])
            self.emit(f'_ = {c};', ind)
            return
        if k == 'if':
            self.emit(f'if ({self.exw(s[1], "bool")})', ind)
            self.emit('{', ind)
            self.stmt(s[2], ind + 1)
            self.emit('}', ind)
            if s[3] is not None:
                self.emit('else', ind)
                self.emit('{', ind)
                self.stmt(s[3], ind + 1)
                self.emit('}', ind)
            return
        if k == 'for':
            _, var, a, b, down, body, _l = s
            lv, typ, isint = self.lvalue(('name', var, 0))
            n = self.new_id()
            self.emit('{', ind)
            self.emit(f'double __end{n} = {self.exw(b, "num")};', ind + 1)
            av = self.exw(a, 'num')
            if isint:
                av = f'W.Truncate({av})'
            cmp = '>=' if down else '<='
            step = '-' if down else '+'
            self.emit(f'for ({lv} = {av}; {lv} {cmp} __end{n}; {lv} = {lv} {step} 1)', ind + 1)
            self.emit('{', ind + 1)
            self.emit('LoopGuard();', ind + 2)
            self.stmt(body, ind + 2)
            self.emit('}', ind + 1)
            self.emit('}', ind)
            return
        if k == 'while':
            self.emit(f'while ({self.exw(s[1], "bool")})', ind)
            self.emit('{', ind)
            self.emit('LoopGuard();', ind + 1)
            self.stmt(s[2], ind + 1)
            self.emit('}', ind)
            return
        if k == 'repeat':
            self.emit('do', ind)
            self.emit('{', ind)
            self.emit('LoopGuard();', ind + 1)
            self.stmt(s[1], ind + 1)
            self.emit('}', ind)
            self.emit(f'while (!{self.exw(s[2], "bool")});', ind)
            return
        if k == 'once':
            n = self.new_id()
            self.fields.append(f'    private bool _once{n};')
            cond = f'!_once{n}'
            if s[1] is not None:
                cond += f' && {self.exw(s[1], "bool")}'
            self.emit(f'if ({cond})', ind)
            self.emit('{', ind)
            self.emit(f'_once{n} = true;', ind + 1)
            self.stmt(s[2], ind + 1)
            self.emit('}', ind)
            return
        if k == 'switch':
            _, sel, cases, default, _l = s
            n = self.new_id()
            sc, st = self.ex(sel)
            ctype = {'num': 'double', 'str': 'string', 'bool': 'bool'}[st]
            self.emit('{', ind)
            self.emit(f'{ctype} __sw{n} = {sc};', ind + 1)
            first = True
            for items, body in cases:
                conds = []
                for a, b in items:
                    if b is None:
                        ac, at = self.ex(a)
                        if st == 'str':
                            conds.append(f'string.Equals(__sw{n}, {self.conv(ac, at, "str")})')
                        else:
                            conds.append(f'__sw{n} == {self.conv(ac, at, st)}')
                    else:
                        conds.append(f'(__sw{n} >= {self.exw(a, "num")} && __sw{n} <= {self.exw(b, "num")})')
                self.emit(f'{"if" if first else "else if"} ({" || ".join(conds)})', ind + 1)
                first = False
                self.emit('{', ind + 1)
                self.stmt(body, ind + 2)
                self.emit('}', ind + 1)
            if default is not None:
                if first:
                    self.stmt(default, ind + 1)
                else:
                    self.emit('else', ind + 1)
                    self.emit('{', ind + 1)
                    self.stmt(default, ind + 2)
                    self.emit('}', ind + 1)
            self.emit('}', ind)
            return
        if k == 'return':
            self.emit('goto __ret;', ind)
            return
        if k == 'break':
            self.emit('break;', ind)
            return
        if k == 'continue':
            self.emit('continue;', ind)
            return
        raise GenError(f'{self.fn.name}: statement {k}')

    # ---- class
    def generate(self):
        fn = self.fn
        lib = self.lib
        cstype = {'num': 'double', 'bool': 'bool', 'str': 'string'}
        vartype = {'num': 'Num', 'bool': 'Flag', 'str': 'Str'}
        # init statements for declared vars/arrays/consts (in declaration order)
        init_lines = []
        saved = self.lines
        self.lines = init_lines
        declared = []
        for kind, items in fn.decls:
            for it in items:
                if kind == 'inputs':
                    continue
                s = fn.sym(it['name'].lower())
                declared.append(s)
                if s.kind == 'const':
                    self.emit(f'{s.cs} = {self.exw(s.init, s.typ)};', 2)
                elif s.kind == 'array':
                    dims = [self.exw(d, 'num') for d in (s.dims or [])]
                    dims_cs = ''.join(f', (int)({d})' for d in dims)
                    init = self.exw(s.init, 'num') if s.init is not None else '0.0'
                    self.emit(f'{s.cs} = new PLArray({init}{dims_cs});', 2)
                elif s.init is not None:
                    v = self.exw(s.init, s.typ)
                    if s.isint:
                        v = f'W.Truncate({v})'
                    self.emit(f'{s.cs}.Init({v});', 2)
        self.lines = []
        for st in fn.body:
            self.stmt(st, 2)
        body_lines = self.lines
        self.lines = saved

        out = []
        out.append(f'public sealed class {fn.cls} : LibFunction')
        out.append('{')
        for p in fn.inputs:
            if p.mode == 'simple':
                out.append(f'    private {cstype[p.typ]} {p.cs}{" = \"\"" if p.typ == "str" else ""};')
            elif p.mode == 'series':
                out.append(f'    private {"ISeries" if p.typ == "num" else "IBSeries"} {p.cs} = null!;')
            elif p.mode == 'ref':
                out.append(f'    private IRef {p.cs} = null!;')
            elif p.mode == 'array':
                out.append(f'    private PLArray {p.cs} = null!;')
        out.append(f'    private readonly {vartype[fn.rettype]} _self;')
        for s in fn.syms.values():
            if s.kind == 'var':
                out.append(f'    private readonly {vartype[s.typ]} {s.cs};')
            elif s.kind == 'array':
                out.append(f'    private PLArray {s.cs} = null!;')
            elif s.kind == 'const':
                out.append(f'    private {cstype[s.typ]} {s.cs}{" = \"\"" if s.typ == "str" else ""};')
        for sid, callee, _m in self.sites:
            out.append(f'    private readonly {callee.cls} c{sid};')
        for t, b in self.argbufs:
            out.append(f'    private readonly {t} {b} = new();')
        for ps, _c in self.pureseries:
            out.append(f'    private readonly ISeries {ps};')
        for sh, _p in self.shifts:
            out.append(f'    private readonly ShiftHost {sh};')
        for cp, cls, _h in self.shift_children:
            out.append(f'    private readonly {cls} {cp};')
        out.extend(self.fields)
        out.append('')
        out.append(f'    public {fn.cls}(LibHost host) : base(host, {"true" if fn.is_series else "false"})')
        out.append('    {')
        out.append(f'        _self = Var(new {vartype[fn.rettype]}());')
        for s in fn.syms.values():
            if s.kind == 'var':
                out.append(f'        {s.cs} = Var(new {vartype[s.typ]}() {{ IntrabarPersist = {"true" if s.ibp else "false"} }});')
        for sid, callee, _m in self.sites:
            out.append(f'        c{sid} = new {callee.cls}(host);')
        for sh, par in self.shifts:
            out.append(f'        {sh} = new ShiftHost(host, {par or "null"});')
        for cp, cls, h in self.shift_children:
            out.append(f'        {cp} = new {cls}({h});')
        for ps, c in self.pureseries:
            out.append(f'        {ps} = new FnSeries(__k => {c});')
        out.append('    }')
        out.append('')
        params = []
        for p in fn.inputs:
            if p.mode == 'simple':
                params.append(f'{cstype[p.typ]} {p.cs}_')
            elif p.mode == 'series':
                params.append(f'{"ISeries" if p.typ == "num" else "IBSeries"} {p.cs}_')
            elif p.mode == 'ref':
                params.append(f'IRef {p.cs}_')
            else:
                params.append(f'PLArray {p.cs}_')
        out.append(f'    public {cstype[fn.rettype]} Call({", ".join(params)})')
        out.append('    {')
        for p in fn.inputs:
            v = f'{p.cs}_'
            if p.mode == 'simple' and p.isint:
                v = f'W.Truncate({v})'
            out.append(f'        {p.cs} = {v};')
        out.append('        if (Enter())')
        out.append('        {')
        out.extend(init_lines)
        out.append('        }')
        out.extend(body_lines)
        out.append('    __ret:')
        out.append('        FlushChildren();')
        out.append('        return _self.Value;')
        out.append('    }')
        out.append('')
        out.append(f'    /// <summary>The value this call site returned <paramref name="ago"/> bars ago.</summary>')
        out.append(f'    public {cstype[fn.rettype]} Hist(int ago) => _self[ago];')
        for sid, callee, m in self.sites:
            out.append(m)
            out.append(f'    private {cstype[callee.rettype]} Hist{sid}(int ago) {{ S{sid}(); return c{sid}.Hist(ago); }}')
        if self.flush_sites:
            out.append('    protected override void FlushChildren()')
            out.append('    {')
            for sid in self.flush_sites:
                out.append(f'        if (!c{sid}.CalledThisPass) S{sid}();')
            out.append('    }')
        out.append('}')
        return out


def generate_all(srcdir, outdir):
    lib = Library(srcdir)
    os.makedirs(outdir, exist_ok=True)
    for f in glob.glob(os.path.join(outdir, '*.g.cs')):
        os.remove(f)
    errors = {}
    manifest = []
    for ln in sorted(lib.fns):
        fn = lib.fns[ln]
        try:
            lines = Emitter(lib, fn).generate()
        except GenError as e:
            errors[fn.name] = str(e)
            continue
        hdr = ['// <auto-generated>', '// Generated by tools/libgen from the MultiCharts function library (behavioural port; no source text).',
               '// Regenerate with: python3 tools/libgen/libgen.py <functions-dir>', '// </auto-generated>',
               '#nullable enable', '#pragma warning disable CS0164, CS0168, CS0219, CS0162, CS0414, CS1717, CS8618',
               'namespace PL2CS.Runtime.Lib.Generated;', '']
        with open(os.path.join(outdir, fn.cls + '.g.cs'), 'w') as fh:
            fh.write('\n'.join(hdr + lines) + '\n')
        manifest.append(fn)
    return lib, manifest, errors


def write_manifest(lib, path):
    rows = []
    for ln in sorted(lib.fns):
        fn = lib.fns[ln]
        rows.append({
            'name': fn.name,
            'class': fn.cls,
            'returns': fn.rettype,
            'series': fn.is_series,
            'inputs': [{'name': p.name, 'type': p.typ, 'mode': p.mode} for p in fn.inputs],
            'words': sorted(fn.words),
            'calls': sorted(lib.fns[c].name for c in fn.calls),
        })
    with open(path, 'w') as fh:
        json.dump(rows, fh, indent=1)


KIND = {('simple', 'num'): 'N', ('simple', 'bool'): 'B', ('simple', 'str'): 'T',
        ('series', 'num'): 'S', ('series', 'bool'): 'Q', ('series', 'str'): 'T'}


def default_reasons(lib, fn, seen=None):
    """Backtest-default categories a function depends on (directly or through the functions it calls)."""
    from words import DEFAULT_WORDS
    seen = set() if seen is None else seen
    if fn.name.lower() in seen:
        return set()
    seen.add(fn.name.lower())
    out = set()
    for w in fn.words:
        if w not in DEFAULT_WORDS:
            continue
        if w.startswith('tm_'):
            out.add('broker')
        elif w == 'dailylimit':
            out.add('symbol')
        elif w.startswith(('tl_', 'text_', 'arw_', 'rectangle', 'tpo_')):
            out.add('drawing')
        elif w in ('insideask', 'insidebid'):
            out.add('quotes')
        elif w.startswith('session') or w == 'barstatus':
            out.add('session')
        elif w in ('symbolcurrencycode', 'portfolio_currencycode', 'convert_currency', 'pmms_get_strategy_named_num'):
            out.add('portfolio')
        elif w in ('print', 'alert', 'setcustomfitnessvalue'):
            out.add('output')
        else:
            out.add('app')
    for c in fn.calls:
        out |= default_reasons(lib, lib.fns[c], seen)
    return out


def write_core_manifest(lib, path):
    """Name and signature table the transpiler routes by (no function bodies)."""
    lines = ['// <auto-generated> by tools/libgen: names and signatures of the MultiCharts function library.',
             '// Kinds: N number, B bool, T string, S numeric series, Q bool series, R numericref, A array.',
             'namespace PL2CS.Core;', '', 'public static partial class LibraryManifest', '{',
             '    public static readonly LibraryEntry[] All =', '    [']
    for ln in sorted(lib.fns):
        fn = lib.fns[ln]
        kinds = ''.join(KIND.get((p.mode, p.typ), 'R' if p.mode == 'ref' else 'A') for p in fn.inputs)
        ret = {'num': 'N', 'bool': 'B', 'str': 'T'}[fn.rettype]
        dr = ','.join(sorted(default_reasons(lib, fn)))
        pure = 'true' if lib.pure_fn(fn) and all(p.mode in ('simple', 'series') and p.typ == 'num' for p in fn.inputs) and fn.rettype == 'num' else 'false'
        lines.append(f'        new("{fn.name}", "{fn.cls}", \'{ret}\', {"true" if fn.is_series else "false"}, "{kinds}", "{dr}", {pure}),')
    lines += ['    ];', '}', '']
    with open(path, 'w') as fh:
        fh.write('\n'.join(lines))


if __name__ == '__main__':
    src = sys.argv[1]
    root = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
    out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(root, 'src', 'PL2CS.Runtime', 'Lib', 'Generated')
    lib, ok, errors = generate_all(src, out)
    write_manifest(lib, os.path.join(root, 'src', 'PL2CS.Runtime', 'Lib', 'library.json'))
    write_core_manifest(lib, os.path.join(root, 'src', 'PL2CS.Core', 'LibraryManifest.g.cs'))
    print(f'generated {len(ok)} of {len(lib.fns)}')
    for k, v in sorted(errors.items()):
        print(f'  ERROR {k}: {v}')
