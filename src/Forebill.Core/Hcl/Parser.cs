using System.Globalization;
using System.Text;

namespace Forebill.Hcl;

/// <summary>Recursive descent parser for the HCL native syntax that Terraform and OpenTofu use.</summary>
public sealed class Parser
{
    const int MaxDepth = 150;
    readonly string _s;
    readonly string _file;
    int _p, _nest, _depth;

    Parser(string text, string file) { _s = text; _file = file; }

    public static Body Parse(string text, string file)
    {
        var p = new Parser(text, file);
        if (text.Length > 0 && text[0] == '\uFEFF') p._p = 1;
        return p.ParseBody(top: true);
    }

    char Cur => _p < _s.Length ? _s[_p] : '\0';
    char At(int o) => _p + o < _s.Length ? _s[_p + o] : '\0';
    bool Eof => _p >= _s.Length;
    int LineAt(int pos) { int n = 1; for (int i = 0; i < pos && i < _s.Length; i++) if (_s[i] == '\n') n++; return n; }
    HclException Fail(string m) => new(m, _file, LineAt(_p));
    Span SpanOf(int start, int end) => new(_file, start, end, LineAt(start));

    void Skip(bool newlines)
    {
        while (!Eof)
        {
            char c = Cur;
            if (c is ' ' or '\t' or '\r') _p++;
            else if (c == '\n' && newlines) _p++;
            else if (c == '#' || c == '/' && At(1) == '/') { while (!Eof && Cur != '\n') _p++; }
            else if (c == '/' && At(1) == '*')
            {
                int e = _s.IndexOf("*/", _p + 2, StringComparison.Ordinal);
                if (e < 0) throw Fail("comment is not closed");
                _p = e + 2;
            }
            else break;
        }
    }
    void Ws() => Skip(_nest > 0);

    static bool IdStart(char c) => char.IsLetter(c) || c == '_';
    static bool IdPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';
    string Ident()
    {
        if (!IdStart(Cur)) throw Fail(Eof ? "file ends too early" : $"expected a name, found '{Cur}'");
        int s = _p;
        while (IdPart(Cur)) _p++;
        return _s[s.._p];
    }
    void Expect(char c)
    {
        if (Cur != c) throw Fail(Eof ? $"expected '{c}' before the end of the file" : $"expected '{c}', found '{Cur}'");
        _p++;
    }
    void Enter() { if (++_depth > MaxDepth) throw Fail("nesting is too deep"); }

    Body ParseBody(bool top)
    {
        Enter();
        int saved = _nest; _nest = 0;
        var body = new Body();
        while (true)
        {
            Skip(true);
            if (Eof) { if (top) break; throw Fail("block is not closed, '}' is missing"); }
            if (Cur == '}') { if (top) throw Fail("unexpected '}'"); _p++; break; }
            int start = _p;
            string name = Ident();
            Skip(false);
            if (Cur == '=' && At(1) != '=')
            {
                _p++;
                var value = ParseExpr();
                body.Attributes[name] = new Attr(name, value, SpanOf(value.Start, value.End));
                Skip(false);
                if (!Eof && Cur != '\n' && Cur != '}') throw Fail($"unexpected '{Cur}' after the value of {name}");
                continue;
            }
            var labels = new List<string>();
            while (Cur != '{')
            {
                if (Cur == '"') labels.Add(PlainString());
                else if (IdStart(Cur)) labels.Add(Ident());
                else throw Fail($"expected '=' or '{{' after {name}");
                Skip(false);
            }
            _p++;
            int inner = _p;
            var child = ParseBody(false);
            body.Blocks.Add(new Block(name, labels, child, SpanOf(start, _p), inner));
        }
        _nest = saved; _depth--;
        return body;
    }

    string PlainString()
    {
        var e = ParseQuoted();
        return e is Literal { Value: string s } ? s : throw Fail("a block label must be plain text");
    }

    Expr ParseExpr()
    {
        Enter();
        Ws();
        int start = _p;
        var e = ParseBinary(0);
        Ws();
        if (Cur == '?')
        {
            _p++;
            _nest++; var yes = ParseExpr(); Ws(); Expect(':'); var no = ParseExprKeepingNewline(); 
            e = new Conditional(e, yes, no) { Start = start, End = no.End };
        }
        _depth--;
        return e;
    }
    // The last operand of a conditional must not swallow the newline that ends the attribute.
    Expr ParseExprKeepingNewline() { Skip(true); _nest--; return ParseExpr(); }

    static readonly string[][] Levels = [["||"], ["&&"], ["==", "!="], ["<=", ">=", "<", ">"], ["+", "-"], ["*", "/", "%"]];

    Expr ParseBinary(int level)
    {
        if (level == Levels.Length) return ParseUnary();
        var left = ParseBinary(level + 1);
        while (true)
        {
            int before = _p;
            Ws();
            string? op = null;
            foreach (var o in Levels[level]) if (string.CompareOrdinal(_s, _p, o, 0, o.Length) == 0) { op = o; break; }
            if (op is null) { _p = before; return left; }
            _p += op.Length;
            Skip(true);
            var right = ParseBinary(level + 1);
            left = new Binary(op, left, right) { Start = left.Start, End = right.End };
        }
    }

    Expr ParseUnary()
    {
        Ws();
        int start = _p;
        if (Cur == '!' && At(1) != '=' || Cur == '-')
        {
            char op = Cur; _p++;
            Enter(); var x = ParseUnary(); _depth--;
            if (op == '-' && x is Literal { Value: decimal d }) return new Literal(-d) { Start = start, End = x.End };
            return new Unary(op, x) { Start = start, End = x.End };
        }
        return ParsePostfix();
    }

    Expr ParsePostfix()
    {
        int start = _p;
        var target = ParsePrimary(out string? root);
        var steps = ParseSteps();
        if (root is not null) return new Traversal(root, steps) { Start = start, End = _p };
        return steps.Count == 0 ? target! : new Access(target!, steps) { Start = start, End = _p };
    }

    List<Step> ParseSteps()
    {
        var steps = new List<Step>();
        while (true)
        {
            if (Cur == '.' && At(1) == '*') { _p += 2; steps.Add(new(null, null, true, true)); }
            else if (Cur == '.' && IdStart(At(1))) { _p++; steps.Add(new(Ident(), null, false)); }
            else if (Cur == '.' && char.IsDigit(At(1)))
            {
                _p++; int s = _p; while (char.IsDigit(Cur)) _p++;
                steps.Add(new(null, new Literal(decimal.Parse(_s[s.._p], CultureInfo.InvariantCulture)), false));
            }
            else if (Cur == '[')
            {
                _p++; _nest++; Ws();
                if (Cur == '*') { _p++; Ws(); _nest--; Expect(']'); steps.Add(new(null, null, true)); }
                else { var i = ParseExpr(); Ws(); _nest--; Expect(']'); steps.Add(new(null, i, false)); }
            }
            else return steps;
        }
    }

    Expr? ParsePrimary(out string? root)
    {
        root = null;
        int start = _p;
        char c = Cur;
        if (c == '(')
        {
            _p++; _nest++; var e = ParseExpr(); Ws(); _nest--; Expect(')');
            return e;
        }
        if (c == '"') return ParseQuoted();
        if (c == '<' && At(1) == '<') return ParseHeredoc();
        if (char.IsDigit(c))
        {
            while (char.IsDigit(Cur)) _p++;
            if (Cur == '.' && char.IsDigit(At(1))) { _p++; while (char.IsDigit(Cur)) _p++; }
            if (Cur is 'e' or 'E' && (char.IsDigit(At(1)) || At(1) is '+' or '-' && char.IsDigit(At(2)))) { _p += 2; while (char.IsDigit(Cur)) _p++; }
            if (!decimal.TryParse(_s[start.._p], NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) throw Fail("number is out of range");
            return new Literal(d) { Start = start, End = _p };
        }
        if (c == '[') return ParseList();
        if (c == '{') return ParseObject();
        if (IdStart(c))
        {
            string id = Ident();
            object? lit = id switch { "true" => true, "false" => false, _ => null };
            if (lit is not null || id == "null") return new Literal(lit) { Start = start, End = _p };
            if (Cur == ':' && At(1) == ':') { while (Cur == ':' || IdPart(Cur)) _p++; id = _s[start.._p]; }
            if (Cur == '(')
            {
                _p++; _nest++;
                var args = new List<Expr>(); bool expand = false;
                for (Ws(); Cur != ')'; Ws())
                {
                    args.Add(ParseExpr()); Ws();
                    if (Cur == '.' && At(1) == '.' && At(2) == '.') { _p += 3; expand = true; Ws(); }
                    if (Cur == ',') _p++; else if (Cur != ')') throw Fail($"expected ',' or ')' in {id}()");
                }
                _nest--; _p++;
                return new Call(id, args, expand) { Start = start, End = _p };
            }
            root = id;
            return null;
        }
        throw Fail(Eof ? "a value is missing at the end of the file" : $"expected a value, found '{(c == '\n' ? "end of line" : c.ToString())}'");
    }

    bool AtWord(string w) => string.CompareOrdinal(_s, _p, w, 0, w.Length) == 0 && !IdPart(At(w.Length));

    Expr ParseList()
    {
        int start = _p; _p++; _nest++; Ws();
        if (AtWord("for")) return ParseFor(start, ']');
        var items = new List<Expr>();
        for (; Cur != ']'; Ws())
        {
            items.Add(ParseExpr()); Ws();
            if (Cur == ',') _p++; else if (Cur != ']') throw Fail("expected ',' or ']' in the list");
        }
        _nest--; _p++;
        return new ListExpr(items) { Start = start, End = _p };
    }

    Expr ParseObject()
    {
        int start = _p; _p++; _nest++; Ws();
        if (AtWord("for")) return ParseFor(start, '}');
        var items = new List<(Expr, Expr)>();
        for (; Cur != '}'; Ws())
        {
            var key = ParseExpr();
            if (key is Traversal { Steps.Count: 0 } t) key = new Literal(t.Root) { Start = t.Start, End = t.End };
            Ws();
            if (Cur is not ('=' or ':')) throw Fail("expected '=' in the map");
            _p++;
            // Entries are separated by newlines, so a value must stop at the end of its line.
            int nest = _nest; _nest = 0; Skip(true); var value = ParseExpr(); Skip(false); _nest = nest;
            items.Add((key, value));
            if (Cur == ',') _p++; else if (Cur is not ('\n' or '}')) throw Fail("expected a new line, ',' or '}' in the map");
        }
        _nest--; _p++;
        return new ObjectExpr(items) { Start = start, End = _p };
    }

    Expr ParseFor(int start, char close)
    {
        _p += 3; Ws();
        string first = Ident(); string? second = null; Ws();
        if (Cur == ',') { _p++; Ws(); second = Ident(); Ws(); }
        if (!AtWord("in")) throw Fail("expected 'in'");
        _p += 2;
        var source = ParseExpr(); Ws(); Expect(':');
        var value = ParseExpr(); Ws();
        Expr? key = null; bool grouped = false;
        if (close == '}') { if (Cur != '=' || At(1) != '>') throw Fail("expected '=>'"); _p += 2; key = value; value = ParseExpr(); Ws(); }
        if (Cur == '.' && At(1) == '.') { _p += 3; grouped = true; Ws(); }
        Expr? cond = null;
        if (AtWord("if")) { _p += 2; cond = ParseExpr(); Ws(); }
        _nest--; Expect(close);
        return new ForExpr(second is null ? null : first, second ?? first, source, key, value, cond, close == '}', grouped) { Start = start, End = _p };
    }

    Expr ParseQuoted()
    {
        int start = _p; Expect('"');
        var parts = new List<Expr>(); var sb = new StringBuilder();
        while (true)
        {
            if (Eof || Cur == '\n') throw Fail("text is not closed, '\"' is missing");
            if (Cur == '"') { _p++; break; }
            if (Cur == '\\')
            {
                char n = At(1); _p += 2;
                if (n is 'u' or 'U')
                {
                    int len = n == 'u' ? 4 : 8;
                    if (_p + len > _s.Length || !int.TryParse(_s.AsSpan(_p, len), NumberStyles.HexNumber, null, out int cp) || cp is > 0x10FFFF or < 0 or >= 0xD800 and <= 0xDFFF) throw Fail("invalid unicode escape");
                    sb.Append(char.ConvertFromUtf32(cp)); _p += len;
                }
                else sb.Append(n switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => n });
                continue;
            }
            TemplateChar(parts, sb);
        }
        return Finish(parts, sb, start);
    }

    void TemplateChar(List<Expr> parts, StringBuilder sb)
    {
        if (Cur is '$' or '%' && At(1) == Cur && At(2) == '{') { sb.Append(Cur).Append('{'); _p += 3; return; }
        if (Cur == '$' && At(1) == '{')
        {
            if (sb.Length > 0) { parts.Add(new Literal(sb.ToString())); sb.Clear(); }
            _p += 2; if (Cur == '~') _p++;
            _nest++; var e = ParseExpr(); Ws(); _nest--;
            if (Cur == '~') _p++;
            Expect('}'); parts.Add(e); return;
        }
        if (Cur == '%' && At(1) == '{')
        {
            // Template directives never change a price; keep the result unknown instead of guessing.
            int e = _s.IndexOf('}', _p); if (e < 0) throw Fail("template directive is not closed");
            _p = e + 1; parts.Add(new Call("__directive", [], false)); return;
        }
        sb.Append(Cur); _p++;
    }

    Expr Finish(List<Expr> parts, StringBuilder sb, int start)
    {
        if (parts.Count == 0) return new Literal(sb.ToString()) { Start = start, End = _p };
        if (sb.Length > 0) parts.Add(new Literal(sb.ToString()));
        return new Template(parts) { Start = start, End = _p };
    }

    Expr ParseHeredoc()
    {
        int start = _p; _p += 2; if (Cur == '-') _p++;
        string tag = Ident();
        while (!Eof && Cur != '\n') _p++;
        _p++;
        var parts = new List<Expr>(); var sb = new StringBuilder();
        while (true)
        {
            if (Eof) throw Fail($"heredoc {tag} is not closed");
            int eol = _s.IndexOf('\n', _p); if (eol < 0) eol = _s.Length;
            if (_s.AsSpan(_p, eol - _p).Trim().SequenceEqual(tag)) { _p = eol; break; }
            while (_p < eol) { TemplateChar(parts, sb); if (_p > eol) { eol = _s.IndexOf('\n', _p); if (eol < 0) eol = _s.Length; } }
            sb.Append('\n'); _p = Math.Min(eol + 1, _s.Length);
        }
        return Finish(parts, sb, start);
    }
}
