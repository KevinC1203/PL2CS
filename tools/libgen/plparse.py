"""PowerLanguage function-source lexer and parser for the PL2CS library generator.

Produces a small AST (tuples/dicts) from a MultiCharts PowerLanguage *function* body.
The AST carries no source comments; only structure is used to generate C#.
"""
import re

class PLSyntaxError(Exception):
    pass

TOKEN_RE = re.compile(r'''
    (?P<ws>[ \t\r\n]+)
  | (?P<lcom>//[^\n]*)
  | (?P<bcom>\{[^}]*\}?)
  | (?P<num>(?:\d+\.\d*|\.\d+|\d+)(?:[eE][+-]?\d+)?)
  | (?P<str>"[^"]*"?)
  | (?P<hash>\#[A-Za-z_]+)
  | (?P<id>@?[A-Za-z_][A-Za-z_0-9]*)
  | (?P<op><>|<=|>=|\+=|-=|\*=|/=|[-+*/=<>()\[\],;:])
  | (?P<bad>.)
''', re.X | re.S)

def lex(src):
    src = src.replace('\ufeff', '')
    toks = []
    line = 1
    for m in TOKEN_RE.finditer(src):
        k = m.lastgroup
        t = m.group(k)
        if k in ('ws', 'lcom', 'bcom'):
            line += t.count('\n')
            continue
        if k == 'bad':
            if t in ('\u3000',):
                continue
            raise PLSyntaxError(f'line {line}: unexpected character {t!r}')
        if k == 'str':
            toks.append(('str', t[1:-1] if t.endswith('"') and len(t) > 1 else t[1:], line))
        elif k == 'num':
            toks.append(('num', t, line))
        elif k == 'hash':
            toks.append(('hash', t.lower(), line))
        elif k == 'id':
            toks.append(('id', t.lstrip('@'), line))
        else:
            toks.append(('op', t, line))
        line += t.count('\n')
    toks.append(('eof', '', line))
    return toks

DECL_INPUT = {'input', 'inputs'}
DECL_VARS = {'var', 'vars', 'variable', 'variables'}
DECL_ARRAYS = {'array', 'arrays'}
DECL_CONST = {'const', 'consts'}
TYPE_WORDS = {'numeric', 'int', 'double', 'float', 'bool', 'truefalse', 'string', 'numericsimple', 'numericseries', 'long'}
PERSIST_WORDS = {'intrabarpersist', 'recalcpersist'}

class Parser:
    def __init__(self, toks):
        self.t = toks
        self.i = 0

    # -- token helpers
    def peek(self, n=0):
        return self.t[min(self.i + n, len(self.t) - 1)]
    def at(self, kind, text=None, n=0):
        k, v, _ = self.peek(n)
        if k != kind:
            return False
        if text is None:
            return True
        return v.lower() == text if kind == 'id' else v == text
    def at_kw(self, *words, n=0):
        k, v, _ = self.peek(n)
        return k == 'id' and v.lower() in words
    def adv(self):
        tok = self.t[self.i]
        if self.i < len(self.t) - 1:
            self.i += 1
        return tok
    def expect(self, kind, text=None):
        if not self.at(kind, text):
            k, v, line = self.peek()
            raise PLSyntaxError(f'line {line}: expected {text or kind}, found {v!r}')
        return self.adv()
    def accept(self, kind, text=None):
        if self.at(kind, text):
            return self.adv()
        return None
    def line(self):
        return self.peek()[2]

    # -- program
    def parse_program(self):
        decls = []
        body = []
        while not self.at('eof'):
            if self.accept('op', ';'):
                continue
            if self.at('op', '['):
                # attribute like [LegacyColorValue = true]
                while not self.at('op', ']') and not self.at('eof'):
                    self.adv()
                self.accept('op', ']')
                continue
            d = self.try_decl()
            if d is not None:
                decls.append(d)
                body.append(('decl', d))
                continue
            body.append(self.stmt())
        return decls, body

    def try_decl(self):
        if not (self.at('id') and self.at('op', ':', 1)):
            return None
        w = self.peek()[1].lower()
        if w in DECL_INPUT:
            self.adv(); self.adv()
            return ('inputs', self.input_list())
        if w in DECL_VARS:
            self.adv(); self.adv()
            return ('vars', self.var_list(arrays=False))
        if w in DECL_ARRAYS:
            self.adv(); self.adv()
            return ('arrays', self.var_list(arrays=True))
        if w in DECL_CONST:
            self.adv(); self.adv()
            return ('consts', self.var_list(arrays=False))
        return None

    def input_list(self):
        items = []
        while True:
            ctype = None
            if self.at_kw(*TYPE_WORDS) and self.at('id', None, 1) and not self.at('op', '(', 1):
                ctype = self.adv()[1].lower()
            name = self.expect('id')[1]
            dims = None
            if self.accept('op', '['):
                dims = []
                while not self.at('op', ']'):
                    dims.append(self.expect('id')[1])
                    self.accept('op', ',')
                self.expect('op', ']')
            self.expect('op', '(')
            kind = self.expect('id')[1].lower()
            default = None
            if self.accept('op', ','):
                default = self.expr()
            self.expect('op', ')')
            items.append({'name': name, 'kind': kind, 'dims': dims, 'ctype': ctype, 'default': default, 'line': self.line()})
            if self.accept('op', ','):
                continue
            break
        self.accept('op', ';')
        return items

    def var_list(self, arrays):
        items = []
        while True:
            persist = False
            ctype = None
            while self.at_kw(*PERSIST_WORDS) or (self.at_kw(*TYPE_WORDS) and self.at('id', None, 1)):
                w = self.adv()[1].lower()
                if w in PERSIST_WORDS:
                    persist = persist or w == 'intrabarpersist'
                else:
                    ctype = w
            name = self.expect('id')[1]
            dims = None
            if self.accept('op', '['):
                dims = []
                while not self.at('op', ']'):
                    dims.append(self.expr())
                    self.accept('op', ',')
                self.expect('op', ']')
            init = None
            if self.accept('op', '('):
                init = self.expr()
                self.expect('op', ')')
            items.append({'name': name, 'dims': dims, 'init': init, 'ctype': ctype, 'ibp': persist, 'array': arrays or dims is not None, 'line': self.line()})
            if self.accept('op', ','):
                continue
            break
        self.accept('op', ';')
        return items

    # -- statements
    def stmt(self):
        line = self.line()
        if self.at_kw('begin'):
            return self.block()
        if self.at_kw('if'):
            self.adv()
            cond = self.expr()
            self.expect_kw('then')
            then = self.stmt_or_empty()
            self.accept('op', ';') if self.at('op', ';') and self.at_kw('else', n=1) else None
            els = None
            if self.at_kw('else'):
                self.adv()
                els = self.stmt_or_empty()
            return ('if', cond, then, els, line)
        if self.at_kw('for'):
            self.adv()
            var = self.expect('id')[1]
            self.expect('op', '=')
            a = self.expr()
            if self.at_kw('to'):
                down = False
            elif self.at_kw('downto'):
                down = True
            else:
                raise PLSyntaxError(f'line {self.line()}: expected to/downto')
            self.adv()
            b = self.expr()
            body = self.stmt_or_empty()
            return ('for', var, a, b, down, body, line)
        if self.at_kw('while'):
            self.adv()
            cond = self.expr()
            body = self.stmt_or_empty()
            return ('while', cond, body, line)
        if self.at_kw('repeat'):
            self.adv()
            body = []
            while not self.at_kw('until'):
                if self.accept('op', ';'):
                    continue
                body.append(self.stmt())
            self.adv()
            cond = self.expr()
            return ('repeat', ('block', body, line), cond, line)
        if self.at_kw('switch'):
            return self.switch()
        if self.at_kw('once'):
            self.adv()
            cond = None
            if self.at('op', '(') :
                # once (cond) stmt  vs  once begin
                save = self.i
                self.adv()
                cond = self.expr()
                self.expect('op', ')')
                if self.at_kw('begin') or not self.at('op', ';'):
                    pass
            body = self.stmt_or_empty()
            return ('once', cond, body, line)
        if self.at('hash'):
            h = self.adv()[1]
            if h == '#return':
                return ('return', line)
            if h in ('#beginalert', '#endalert', '#begincmtry', '#endcmtry', '#events', '#end'):
                return ('empty', line)
            raise PLSyntaxError(f'line {line}: unsupported directive {h}')
        if self.at_kw('break'):
            self.adv()
            return ('break', line)
        if self.at_kw('continue'):
            self.adv()
            return ('continue', line)
        if self.at_kw('return'):
            self.adv()
            return ('return', line)
        if self.at('op', ';'):
            self.adv()
            return ('empty', line)
        d = self.try_decl()
        if d is not None:
            return ('decl', d)
        e = self.postfix()
        if self.accept('op', '='):
            v = self.expr()
            return ('assign', e, v, line)
        for op in ('+=', '-=', '*=', '/='):
            if self.accept('op', op):
                v = self.expr()
                return ('assign', e, ('bin', op[0], e, v), line)
        return ('expr', e, line)

    def stmt_or_empty(self):
        if self.at('op', ';'):
            return ('empty', self.line())
        return self.stmt()

    def expect_kw(self, w):
        if not self.at_kw(w):
            raise PLSyntaxError(f'line {self.line()}: expected {w}, found {self.peek()[1]!r}')
        self.adv()

    def block(self):
        line = self.line()
        self.expect_kw('begin')
        body = []
        while not self.at_kw('end'):
            if self.at('eof'):
                raise PLSyntaxError(f'line {line}: unterminated begin')
            if self.accept('op', ';'):
                continue
            body.append(self.stmt())
        self.adv()
        return ('block', body, line)

    def switch(self):
        line = self.line()
        self.adv()
        self.expect('op', '(')
        sel = self.expr()
        self.expect('op', ')')
        self.expect_kw('begin')
        cases = []
        default = None
        while not self.at_kw('end'):
            if self.accept('op', ';'):
                continue
            if self.at_kw('case'):
                self.adv()
                items = []
                while True:
                    a = self.expr()
                    b = None
                    if self.at_kw('to'):
                        self.adv()
                        b = self.expr()
                    items.append((a, b))
                    if self.accept('op', ','):
                        continue
                    break
                self.expect('op', ':')
                body = []
                while not (self.at_kw('case') or self.at_kw('default') or self.at_kw('end')):
                    if self.accept('op', ';'):
                        continue
                    body.append(self.stmt())
                cases.append((items, ('block', body, line)))
            elif self.at_kw('default'):
                self.adv()
                self.expect('op', ':')
                body = []
                while not (self.at_kw('case') or self.at_kw('end')):
                    if self.accept('op', ';'):
                        continue
                    body.append(self.stmt())
                default = ('block', body, line)
            else:
                raise PLSyntaxError(f'line {self.line()}: expected case in switch, found {self.peek()[1]!r}')
        self.adv()
        return ('switch', sel, cases, default, line)

    # -- expressions
    def expr(self):
        return self.or_expr()
    def or_expr(self):
        a = self.and_expr()
        while self.at_kw('or'):
            self.adv()
            a = ('bin', 'or', a, self.and_expr())
        return a
    def and_expr(self):
        a = self.not_expr()
        while self.at_kw('and'):
            self.adv()
            a = ('bin', 'and', a, self.not_expr())
        return a
    def not_expr(self):
        if self.at_kw('not'):
            self.adv()
            return ('not', self.not_expr())
        return self.cmp_expr()
    def cmp_expr(self):
        a = self.add_expr()
        while self.at('op') and self.peek()[1] in ('=', '<>', '<', '>', '<=', '>='):
            op = self.adv()[1]
            a = ('bin', op, a, self.add_expr())
        return a
    def add_expr(self):
        a = self.mul_expr()
        while self.at('op') and self.peek()[1] in ('+', '-'):
            op = self.adv()[1]
            a = ('bin', op, a, self.mul_expr())
        return a
    def mul_expr(self):
        a = self.unary()
        while self.at('op') and self.peek()[1] in ('*', '/'):
            op = self.adv()[1]
            a = ('bin', op, a, self.unary())
        return a
    def unary(self):
        if self.at('op', '-'):
            self.adv()
            return ('neg', self.unary())
        if self.at('op', '+'):
            self.adv()
            return self.unary()
        if self.at_kw('not'):
            self.adv()
            return ('not', self.unary())
        return self.postfix()

    def postfix(self):
        e = self.primary()
        while True:
            if self.at('op', '['):
                self.adv()
                idx = [self.expr()]
                while self.accept('op', ','):
                    idx.append(self.expr())
                self.expect('op', ']')
                e = ('index', e, idx)
                continue
            if self.at_kw('of') and (self.at_kw('data', n=1) or re.fullmatch(r'data\d+', self.peek(1)[1].lower() if self.peek(1)[0] == 'id' else '')):
                self.adv()
                e = ('stream', e, self.stream_ref())
                continue
            if self.at('id') and (re.fullmatch(r'data\d+', self.peek()[1].lower()) or (self.peek()[1].lower() == 'data' and self.at('op', '(', 1))):
                e = ('stream', e, self.stream_ref())
                continue
            break
        return e

    def stream_ref(self):
        w = self.adv()[1].lower()
        if w == 'data':
            self.expect('op', '(')
            x = self.expr()
            self.expect('op', ')')
            return x
        return ('num', w[4:])

    def primary(self):
        k, v, line = self.peek()
        if k == 'num':
            self.adv()
            return ('num', v)
        if k == 'str':
            self.adv()
            return ('str', v)
        if k == 'op' and v == '(':
            self.adv()
            e = self.expr()
            self.expect('op', ')')
            return e
        if k == 'id':
            self.adv()
            lw = v.lower()
            if lw == 'true':
                return ('bool', True)
            if lw == 'false':
                return ('bool', False)
            if self.at('op', '('):
                self.adv()
                args = []
                if not self.at('op', ')'):
                    while True:
                        a = self.expr()
                        fmt = []
                        while self.at('op', ':') and self.peek(1)[0] in ('num', 'id'):
                            self.adv()
                            fmt.append(self.unary())
                        if fmt:
                            a = ('fmt', a, fmt)
                        args.append(a)
                        if self.accept('op', ','):
                            continue
                        break
                self.expect('op', ')')
                return ('call', v, args, line)
            return ('name', v, line)
        raise PLSyntaxError(f'line {line}: unexpected token {v!r}')


def parse(src):
    p = Parser(lex(src))
    return p.parse_program()
