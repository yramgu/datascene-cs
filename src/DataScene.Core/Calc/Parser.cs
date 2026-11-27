using System.Globalization;
using System.Text;

namespace DataScene.Core.Calc;

/// <summary>A syntax error at a 1-based character offset (Python SyntaxError.offset), or null when unknown.</summary>
internal sealed class SyntaxErr(int? offset) : Exception("syntax error")
{
    public int? Offset { get; } = offset;
}

/// <summary>
/// A recursive-descent parser for Python's expression grammar (eval mode), enough to accept every allowed
/// calculated field and to recognise the forbidden constructs by their ast names.
/// </summary>
internal sealed class Parser
{
    private enum T { Name, Number, String, Op, Error, Eof }

    private sealed record Tok(T Kind, string Text, int Pos, object? Value = null, string Flags = "");

    private static readonly HashSet<string> HardKeywords =
    [
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del",
        "elif", "else", "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda",
        "nonlocal", "not", "or", "pass", "raise", "return", "try", "while", "with", "yield",
    ];

    private static readonly string[] Ops3 = ["**=", "//=", ">>=", "<<=", "..."];
    private static readonly string[] Ops2 = ["**", "//", "==", "!=", "<=", ">=", ":=", "->", "<<", ">>", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "@="];
    private const string Ops1 = "+-*/%@<>()[]{},:.~|&^=;!";

    private readonly List<Tok> toks = [];
    private readonly int length;
    private int? unclosedBracket;  // 0-based position of the innermost bracket open at the end of the text
    private int p;
    private int depth;

    private Parser(string text)
    {
        length = text.Length;
        Lex(text);
    }

    /// <summary>Parse a whole expression (already stripped). Throws SyntaxErr.</summary>
    public static Node Parse(string text)
    {
        var parser = new Parser(text);
        var node = parser.Expression();
        if (parser.Cur.Kind != T.Eof) throw parser.Fail();
        return node;
    }

    // ---- lexer ---------------------------------------------------------------------------------------

    private void Lex(string s)
    {
        var brackets = new Stack<(char, int)>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c is ' ' or '\t' or '\f' or '\n' or '\r')
            {
                i++;
                continue;
            }
            if (c == '#')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c == '\\' && i + 1 < s.Length && s[i + 1] == '\n')
            {
                i += 2;
                continue;
            }
            if (IsIdStart(c))
            {
                var j = i + 1;
                while (j < s.Length && IsIdChar(s[j])) j++;
                var word = s[i..j];
                if (j < s.Length && s[j] is '\'' or '"' && IsStringPrefix(word))
                {
                    if (!LexString(s, i, j, word.ToLowerInvariant(), out i)) return;
                    continue;
                }
                toks.Add(new Tok(T.Name, word, i));
                i = j;
                continue;
            }
            if (c is '\'' or '"')
            {
                if (!LexString(s, i, i, "", out i)) return;
                continue;
            }
            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1])))
            {
                if (!LexNumber(s, ref i)) return;
                continue;
            }
            var op = Ops3.FirstOrDefault(o => string.CompareOrdinal(s, i, o, 0, 3) == 0)
                     ?? Ops2.FirstOrDefault(o => string.CompareOrdinal(s, i, o, 0, 2) == 0)
                     ?? (Ops1.Contains(c) ? c.ToString() : null);
            if (op is null)
            {
                toks.Add(new Tok(T.Error, c.ToString(), i));
                return;
            }
            if (op is "(" or "[" or "{") brackets.Push((op[0], i));
            else if (op is ")" or "]" or "}")
            {
                if (brackets.Count == 0 || brackets.Pop().Item1 != (op == ")" ? '(' : op == "]" ? '[' : '{'))
                {
                    toks.Add(new Tok(T.Error, op, i));
                    return;
                }
            }
            toks.Add(new Tok(T.Op, op, i));
            i += op.Length;
        }
        if (brackets.Count > 0) unclosedBracket = brackets.Peek().Item2;
        toks.Add(new Tok(T.Eof, "", s.Length));
    }

    private static bool IsIdStart(char c) =>
        c == '_' || char.IsLetter(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.LetterNumber;

    private static bool IsIdChar(char c) =>
        IsIdStart(c) || char.IsDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;

    private static bool IsStringPrefix(string w) =>
        w.ToLowerInvariant() is "r" or "u" or "b" or "f" or "br" or "rb" or "fr" or "rf";

    private bool LexString(string s, int start, int quoteAt, string prefix, out int next)
    {
        var q = s[quoteAt];
        var triple = quoteAt + 2 < s.Length && s[quoteAt + 1] == q && s[quoteAt + 2] == q;
        var delim = triple ? new string(q, 3) : q.ToString();
        var j = quoteAt + delim.Length;
        var raw = prefix.Contains('r');
        var body = new StringBuilder();
        while (true)
        {
            if (j >= s.Length || (!triple && s[j] == '\n'))
            {
                toks.Add(new Tok(T.Error, "", start));  // unterminated string literal
                next = s.Length;
                return false;
            }
            if (string.CompareOrdinal(s, j, delim, 0, delim.Length) == 0) break;
            if (s[j] == '\\' && j + 1 < s.Length)
            {
                if (raw)
                {
                    body.Append(s, j, 2);
                    j += 2;
                    continue;
                }
                j = Unescape(s, j, body);
                continue;
            }
            body.Append(s[j]);
            j++;
        }
        next = j + delim.Length;
        toks.Add(new Tok(T.String, s[start..next], start, body.ToString(), prefix));
        return true;
    }

    private static int Unescape(string s, int j, StringBuilder sb)
    {
        var e = s[j + 1];
        switch (e)
        {
            case '\n': return j + 2;
            case '\\': sb.Append('\\'); return j + 2;
            case '\'': sb.Append('\''); return j + 2;
            case '"': sb.Append('"'); return j + 2;
            case 'a': sb.Append('\a'); return j + 2;
            case 'b': sb.Append('\b'); return j + 2;
            case 'f': sb.Append('\f'); return j + 2;
            case 'n': sb.Append('\n'); return j + 2;
            case 'r': sb.Append('\r'); return j + 2;
            case 't': sb.Append('\t'); return j + 2;
            case 'v': sb.Append('\v'); return j + 2;
            case 'x' or 'u' or 'U':
                var len = e == 'x' ? 2 : e == 'u' ? 4 : 8;
                if (j + 2 + len <= s.Length && int.TryParse(s.AsSpan(j + 2, len), NumberStyles.HexNumber, null, out var code))
                {
                    sb.Append(char.ConvertFromUtf32(code));
                    return j + 2 + len;
                }
                sb.Append('\\').Append(e);
                return j + 2;
            default:
                if (e is >= '0' and <= '7')
                {
                    var k = j + 1;
                    var v = 0;
                    while (k < s.Length && k < j + 4 && s[k] is >= '0' and <= '7') v = v * 8 + (s[k++] - '0');
                    sb.Append((char)v);
                    return k;
                }
                sb.Append('\\').Append(e);  // unknown escapes stay as written
                return j + 2;
        }
    }

    private bool LexNumber(string s, ref int i)
    {
        var start = i;
        var j = i;
        object value;
        string? rejected = null;
        if (s[j] == '0' && j + 1 < s.Length && "xXoObB".Contains(s[j + 1]))
        {
            var radix = char.ToLowerInvariant(s[j + 1]) switch { 'x' => 16, 'o' => 8, _ => 2 };
            j += 2;
            var digits = new StringBuilder();
            while (j < s.Length && (Uri.IsHexDigit(s[j]) || s[j] == '_'))
            {
                if (s[j] != '_') digits.Append(s[j]);
                j++;
            }
            try
            {
                value = digits.ToString().Aggregate(0L, (acc, ch) => checked(acc * radix + Convert.ToInt32(ch.ToString(), 16)));
            }
            catch
            {
                toks.Add(new Tok(T.Error, "", start));
                return false;
            }
        }
        else
        {
            while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] == '_')) j++;
            var isFloat = false;
            if (j < s.Length && s[j] == '.')
            {
                isFloat = true;
                j++;
                while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] == '_')) j++;
            }
            if (j < s.Length && s[j] is 'e' or 'E')
            {
                var k = j + 1;
                if (k < s.Length && s[k] is '+' or '-') k++;
                if (k < s.Length && char.IsAsciiDigit(s[k]))
                {
                    isFloat = true;
                    j = k;
                    while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] == '_')) j++;
                }
            }
            var text = s[start..j].Replace("_", "");
            if (j < s.Length && s[j] is 'j' or 'J')
            {
                j++;
                var d = double.Parse(text, CultureInfo.InvariantCulture);
                rejected = (Math.Floor(d) == d && Math.Abs(d) < 1e16 ? Py.IntText(d) : Py.FloatRepr(d)) + "j";
                value = 0.0;
            }
            else if (isFloat)
            {
                value = double.Parse(text, CultureInfo.InvariantCulture);
            }
            else
            {
                if (text.Length > 1 && text[0] == '0' && text.Any(ch => ch != '0'))
                {
                    toks.Add(new Tok(T.Error, "", start));  // leading zeros are not permitted
                    return false;
                }
                value = long.TryParse(text, CultureInfo.InvariantCulture, out var l) ? l : double.Parse(text, CultureInfo.InvariantCulture);
            }
        }
        if (j < s.Length && IsIdChar(s[j]))
        {
            toks.Add(new Tok(T.Error, "", start));  // invalid decimal literal
            return false;
        }
        toks.Add(new Tok(T.Number, s[start..j], start, value, rejected ?? ""));
        i = j;
        return true;
    }

    // ---- parser --------------------------------------------------------------------------------------

    private Tok Cur => toks[p];

    private Tok Peek(int k = 1) => toks[Math.Min(p + k, toks.Count - 1)];

    private bool IsOp(string op) => Cur.Kind == T.Op && Cur.Text == op;

    private bool IsKw(string kw) => Cur.Kind == T.Name && Cur.Text == kw;

    private SyntaxErr Fail()
    {
        var t = Cur;
        if (t.Kind == T.Eof && unclosedBracket is { } b) return new SyntaxErr(b + 1);
        return new SyntaxErr(t.Pos + 1);
    }

    private void Expect(string op)
    {
        if (!IsOp(op)) throw Fail();
        p++;
    }

    private void ExpectKw(string kw)
    {
        if (!IsKw(kw)) throw Fail();
        p++;
    }

    private Node Expression()
    {
        if (++depth > 200) throw new CalcError("The expression is too deeply nested");
        try
        {
            if (IsKw("lambda")) return Lambda();
            var body = Disjunction();
            if (!IsKw("if")) return body;
            p++;
            var test = Disjunction();
            ExpectKw("else");
            var orElse = Expression();
            return new IfExpNode(test, body, orElse);
        }
        finally
        {
            depth--;
        }
    }

    private Node Lambda()
    {
        p++;
        while (!IsOp(":"))
        {
            if (Cur.Kind is T.Eof or T.Error) throw Fail();
            p++;
        }
        p++;
        Expression();
        return new RejectedNode("Lambda");
    }

    /// <summary>An expression where := is allowed (parentheses, call arguments, list/set items).</summary>
    private Node NamedExpression()
    {
        if (Cur.Kind == T.Name && !HardKeywords.Contains(Cur.Text) && Peek().Kind == T.Op && Peek().Text == ":=")
        {
            p += 2;
            Expression();
            return new RejectedNode("NamedExpr");
        }
        return Expression();
    }

    private Node StarOrNamed()
    {
        if (IsOp("*"))
        {
            p++;
            BitOr();
            return new RejectedNode("Starred");
        }
        return NamedExpression();
    }

    private Node Disjunction()
    {
        var first = Conjunction();
        if (!IsKw("or")) return first;
        var values = new List<Node> { first };
        while (IsKw("or"))
        {
            p++;
            values.Add(Conjunction());
        }
        return new BoolOpNode("or", values);
    }

    private Node Conjunction()
    {
        var first = Inversion();
        if (!IsKw("and")) return first;
        var values = new List<Node> { first };
        while (IsKw("and"))
        {
            p++;
            values.Add(Inversion());
        }
        return new BoolOpNode("and", values);
    }

    private Node Inversion()
    {
        if (IsKw("not"))
        {
            p++;
            return new UnaryOpNode("not", Inversion());
        }
        return Comparison();
    }

    private Node Comparison()
    {
        var left = BitOr();
        var ops = new List<string>();
        var rights = new List<Node>();
        while (true)
        {
            string? op = null;
            if (Cur.Kind == T.Op && Cur.Text is "==" or "!=" or "<" or "<=" or ">" or ">=")
            {
                op = Cur.Text;
                p++;
            }
            else if (IsKw("in"))
            {
                op = "in";
                p++;
            }
            else if (IsKw("not") && Peek().Kind == T.Name && Peek().Text == "in")
            {
                op = "not in";
                p += 2;
            }
            else if (IsKw("is"))
            {
                p++;
                op = "is";
                if (IsKw("not"))
                {
                    p++;
                    op = "is not";
                }
            }
            if (op is null) break;
            ops.Add(op);
            rights.Add(BitOr());
        }
        return ops.Count == 0 ? left : new CompareNode(left, ops, rights);
    }

    private Node Binary(Func<Node> next, params string[] ops)
    {
        var left = next();
        while (Cur.Kind == T.Op && ops.Contains(Cur.Text))
        {
            var op = Cur.Text;
            p++;
            left = new BinOpNode(op, left, next());
        }
        return left;
    }

    private Node BitOr() => Binary(BitXor, "|");
    private Node BitXor() => Binary(BitAnd, "^");
    private Node BitAnd() => Binary(Shift, "&");
    private Node Shift() => Binary(Sum, "<<", ">>");
    private Node Sum() => Binary(Term, "+", "-");
    private Node Term() => Binary(Factor, "*", "/", "//", "%", "@");

    private Node Factor()
    {
        if (Cur.Kind == T.Op && Cur.Text is "+" or "-" or "~")
        {
            var op = Cur.Text;
            p++;
            return new UnaryOpNode(op, Factor());
        }
        return Power();
    }

    private Node Power()
    {
        Node left;
        if (IsKw("await"))
        {
            p++;
            Primary();
            left = new RejectedNode("Await");
        }
        else left = Primary();
        if (!IsOp("**")) return left;
        p++;
        return new BinOpNode("**", left, Factor());
    }

    private Node Primary()
    {
        var node = Atom();
        while (true)
        {
            if (IsOp("."))
            {
                p++;
                if (Cur.Kind != T.Name) throw Fail();
                node = new AttributeNode(node, Cur.Text);
                p++;
            }
            else if (IsOp("("))
            {
                p++;
                node = Call(node);
            }
            else if (IsOp("["))
            {
                p++;
                Slices();
                Expect("]");
                node = new RejectedNode("Subscript");
            }
            else return node;
        }
    }

    private void Slices()
    {
        do
        {
            if (IsOp("]")) break;
            if (!IsOp(":")) StarOrNamed();
            if (IsOp(":"))
            {
                p++;
                if (!IsOp(":") && !IsOp("]") && !IsOp(",")) Expression();
                if (IsOp(":"))
                {
                    p++;
                    if (!IsOp("]") && !IsOp(",")) Expression();
                }
            }
            if (!IsOp(",")) break;
            p++;
        } while (true);
    }

    private Node Call(Node func)
    {
        var args = new List<Node>();
        var keywords = 0;
        while (!IsOp(")"))
        {
            if (IsOp("*"))
            {
                p++;
                Expression();
                args.Add(new RejectedNode("Starred"));
            }
            else if (IsOp("**"))
            {
                p++;
                Expression();
                keywords++;
            }
            else if (Cur.Kind == T.Name && Peek().Kind == T.Op && Peek().Text == "=")
            {
                if (HardKeywords.Contains(Cur.Text)) throw Fail();
                p += 2;
                Expression();
                keywords++;
            }
            else
            {
                if (keywords > 0) throw Fail();  // positional argument follows keyword argument
                var arg = NamedExpression();
                if (IsKw("for") || (IsKw("async") && Peek().Text == "for"))
                {
                    Comprehension();
                    arg = new RejectedNode("GeneratorExp");
                }
                args.Add(arg);
            }
            if (!IsOp(",")) break;
            p++;
        }
        Expect(")");
        return new CallNode(func, args, keywords);
    }

    private void Comprehension()
    {
        while (IsKw("for") || (IsKw("async") && Peek().Text == "for"))
        {
            if (IsKw("async")) p++;
            p++;
            do
            {
                if (IsOp("*")) p++;
                BitOr();
                if (!IsOp(",")) break;
                p++;
            } while (!IsKw("in"));
            ExpectKw("in");
            Disjunction();
            while (IsKw("if"))
            {
                p++;
                Disjunction();
            }
        }
    }

    private Node Atom()
    {
        var t = Cur;
        switch (t.Kind)
        {
            case T.Name:
                if (t.Text is "True" or "False" or "None")
                {
                    p++;
                    return new ConstantNode(t.Text == "None" ? null : t.Text == "True");
                }
                if (HardKeywords.Contains(t.Text)) throw Fail();
                p++;
                return new NameNode(t.Text);
            case T.Number:
                p++;
                return t.Flags.Length > 0 ? new ConstantNode(null, t.Flags) : new ConstantNode(t.Value);
            case T.String:
                return Strings();
            case T.Op when t.Text == "(":
                p++;
                return Group();
            case T.Op when t.Text == "[":
                p++;
                return ListDisplay();
            case T.Op when t.Text == "{":
                p++;
                return BraceDisplay();
            case T.Op when t.Text == "...":
                p++;
                return new ConstantNode(null, "Ellipsis");
            default:
                throw Fail();
        }
    }

    private Node Strings()
    {
        var sb = new StringBuilder();
        bool anyF = false, anyBytes = false, anyStr = false;
        while (Cur.Kind == T.String)
        {
            var prefix = Cur.Flags;
            if (prefix.Contains('f')) anyF = true;
            if (prefix.Contains('b')) anyBytes = true;
            else anyStr = true;
            if (anyBytes && anyStr) throw Fail();  // cannot mix bytes and nonbytes literals
            sb.Append((string)Cur.Value!);
            p++;
        }
        if (anyF) return new RejectedNode("JoinedStr");
        if (anyBytes) return new ConstantNode(null, "b" + Py.Repr(sb.ToString()));
        return new ConstantNode(sb.ToString());
    }

    private Node Group()
    {
        if (IsOp(")"))
        {
            p++;
            return new SequenceNode(false, []);
        }
        if (IsKw("yield")) throw Fail();
        var first = StarOrNamed();
        if (IsKw("for") || (IsKw("async") && Peek().Text == "for"))
        {
            Comprehension();
            Expect(")");
            return new RejectedNode("GeneratorExp");
        }
        if (!IsOp(","))
        {
            if (first is RejectedNode { TypeName: "Starred" }) throw Fail();
            Expect(")");
            return first;
        }
        var elts = new List<Node> { first };
        while (IsOp(","))
        {
            p++;
            if (IsOp(")")) break;
            elts.Add(StarOrNamed());
        }
        Expect(")");
        return new SequenceNode(false, elts);
    }

    private Node ListDisplay()
    {
        if (IsOp("]"))
        {
            p++;
            return new SequenceNode(true, []);
        }
        var first = StarOrNamed();
        if (IsKw("for") || (IsKw("async") && Peek().Text == "for"))
        {
            Comprehension();
            Expect("]");
            return new RejectedNode("ListComp");
        }
        var elts = new List<Node> { first };
        while (IsOp(","))
        {
            p++;
            if (IsOp("]")) break;
            elts.Add(StarOrNamed());
        }
        Expect("]");
        return new SequenceNode(true, elts);
    }

    private Node BraceDisplay()
    {
        if (IsOp("}"))
        {
            p++;
            return new RejectedNode("Dict");
        }
        var isDict = false;
        if (IsOp("**"))
        {
            p++;
            BitOr();
            isDict = true;
        }
        else
        {
            StarOrNamed();
            if (IsOp(":"))
            {
                p++;
                Expression();
                isDict = true;
            }
        }
        if (IsKw("for") || (IsKw("async") && Peek().Text == "for"))
        {
            Comprehension();
            Expect("}");
            return new RejectedNode(isDict ? "DictComp" : "SetComp");
        }
        while (IsOp(","))
        {
            p++;
            if (IsOp("}")) break;
            if (isDict)
            {
                if (IsOp("**"))
                {
                    p++;
                    BitOr();
                }
                else
                {
                    Expression();
                    Expect(":");
                    Expression();
                }
            }
            else StarOrNamed();
        }
        Expect("}");
        return new RejectedNode(isDict ? "Dict" : "Set");
    }
}
