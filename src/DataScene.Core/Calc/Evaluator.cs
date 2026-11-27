using DataScene.Core.Data;

namespace DataScene.Core.Calc;

/// <summary>Python calc._Evaluator: walks the tree, allowing only the whitelisted node types.</summary>
internal sealed class Evaluator(Table table, IReadOnlyDictionary<string, string> quoted)
{
    private static readonly Dictionary<string, string> Described = new()
    {
        ["Attribute"] = "A dot (.)", ["Subscript"] = "Brackets [ ]", ["Lambda"] = "lambda", ["Dict"] = "A {…} dict",
        ["Set"] = "A {…} set", ["ListComp"] = "A comprehension", ["GeneratorExp"] = "A comprehension",
        ["NamedExpr"] = ":=", ["JoinedStr"] = "An f-string", ["Starred"] = "*",
    };

    private int N => table.RowCount;

    private static string Describe(Node node) => node switch
    {
        RejectedNode r => Described.GetValueOrDefault(r.TypeName, r.TypeName),
        AttributeNode => "A dot (.)",
        NameNode => "Name",
        CallNode => "Call",
        _ => node.GetType().Name.Replace("Node", ""),
    };

    private V Column(string name)
    {
        name = quoted.GetValueOrDefault(name, name);
        if (table.TryGet(name, out var c)) return Ops.FromColumn(c);
        var close = Difflib.GetCloseMatches(name, table.Names, 1);
        var hint = close.Count > 0 ? $" Did you mean {Tokens.Quote(close[0])}?" : "";
        if (!Tokens.IsIdent(name) || name.Contains(' ')) hint += " Write names with spaces or symbols in backticks: `my field`.";
        throw new CalcError($"There is no field named {Py.Repr(name)}.{hint}");
    }

    public V Eval(Node node)
    {
        switch (node)
        {
            case ConstantNode c:
                if (c.RejectedRepr is { } repr) throw new CalcError($"{repr} is not allowed in a calculated field");
                return c.Value switch
                {
                    null => new Scalar(double.NaN),  // a blank, e.g. where(evm_pct > 3, evm_pct, None)
                    _ => new Scalar(c.Value),
                };
            case NameNode n:
                // A bare name is a field, even one called like a function (day, hour, min…): only name(…) calls.
                if (Functions.Table.ContainsKey(n.Id) && !table.Has(quoted.GetValueOrDefault(n.Id, n.Id)))
                    throw new CalcError($"{n.Id} is a function: write {n.Id}(…)");
                return Column(n.Id);
            case BinOpNode b:
                return BinOp(b);
            case UnaryOpNode u:
                return UnaryOp(u);
            case BoolOpNode bo:
            {
                var values = bo.Values.Select(v => Ops.Truth(Eval(v))).ToList();
                return values.Aggregate(bo.Op == "and" ? Ops.And : Ops.Or);
            }
            case CompareNode cmp:
                return Compare(cmp);
            case IfExpNode ie:
                return Ops.Where(Eval(ie.Test), Eval(ie.Body), Eval(ie.OrElse), N);
            case CallNode call:
                return Call(call);
            case SequenceNode:
                throw new CalcError("A list of values is only allowed after \"in\"");
            default:
                throw new CalcError($"{Describe(node)} is not allowed in a calculated field");
        }
    }

    private V BinOp(BinOpNode b)
    {
        if (!Ops.OpWords.TryGetValue(b.Op, out var word))
            throw new CalcError("Only + − * / // % ** are allowed between values");
        var a = Eval(b.Left);
        var c = Eval(b.Right);
        try
        {
            return Ops.Arith(b.Op, a, c, N);
        }
        catch (PyTypeError)
        {
            throw new CalcError($"Can't {word} these values: is one of them text? Use num(x) for a number or str(x) for text");
        }
    }

    private V UnaryOp(UnaryOpNode u)
    {
        var v = Eval(u.Operand);
        return u.Op switch
        {
            "not" => Ops.Not(v),
            "-" => Ops.Negate(v),
            "+" => v,
            _ => throw new CalcError("~ is not allowed: use not"),
        };
    }

    private V Compare(CompareNode node)
    {
        V? result = null;
        var left = Eval(node.Left);
        for (var k = 0; k < node.Ops.Count; k++)
        {
            var op = node.Ops[k];
            var rightNode = node.Comparators[k];
            V part;
            V? right;
            if (op is "in" or "not in")
            {
                if (rightNode is not SequenceNode seq)
                    throw new CalcError("\"in\" needs a list of values, e.g. band in (\"B7\", \"B20\")");
                var choices = seq.Elts.Select(Eval).ToList();
                if (left is Scalar)
                    throw new CalcError("\"in\" needs a field on its left, e.g. band in (\"B7\", \"B20\")");
                var isin = Ops.IsIn(left, choices);
                part = op == "in" ? isin : Ops.Not(isin);
                right = null;
            }
            else
            {
                right = Eval(rightNode);
                if (op is "is" or "is not")
                    throw new PyError(op == "is" ? "<class 'ast.Is'>" : "<class 'ast.IsNot'>");
                try
                {
                    part = Ops.Compare(op, left, right, N);
                }
                catch (PyTypeError)
                {
                    throw new CalcError("Can't compare these values: is one of them text and the other a number?");
                }
            }
            result = result is null ? part : Ops.And(Ops.Truth(result), Ops.Truth(part));
            left = right!;
        }
        return result!;
    }

    private V Call(CallNode node)
    {
        if (node.Func is AttributeNode attr)
            throw new CalcError($"Methods such as .{attr.Attr}() are not allowed: use the functions listed");
        if (node.Func is not NameNode name || !Functions.Table.TryGetValue(name.Id, out var fn))
        {
            var shown = node.Func is NameNode nn ? nn.Id : Describe(node.Func);
            throw new CalcError($"Unknown function {Py.Repr(shown)}. Available: {string.Join(", ", Functions.Table.Keys)}");
        }
        if (node.KeywordCount > 0) throw new CalcError($"{name.Id}() takes plain arguments, not name=value");
        if (node.Args.Count < fn.MinArgs || node.Args.Count > fn.MaxArgs)
            throw new CalcError($"Wrong number of arguments. Usage: {fn.Help}");
        var args = node.Args.Select(Eval).ToList();
        try
        {
            return Functions.Call(name.Id, args, N);
        }
        catch (Exception ex) when (ex is PyTypeError or PyValueError)
        {
            throw new CalcError($"{name.Id}() can't use these values. Usage: {fn.Help}");
        }
    }
}
