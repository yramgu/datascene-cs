using DataScene.Core.Data;
using DataScene.Core.Pipeline;

namespace DataScene.Core.Calc;

/// <summary>A function a calculated field may call: its argument counts and its one-line help.</summary>
public sealed record CalcFunction(string Name, int MinArgs, int MaxArgs, string Help);

/// <summary>The functions of Python calc.FUNCTIONS, in the same order and with the same help texts.</summary>
internal static class Functions
{
    private delegate V Impl(IReadOnlyList<V> args, int n);

    private static readonly List<(CalcFunction Info, Impl Fn)> All =
    [
        (new("abs", 1, 1, "abs(x): absolute value"), (a, n) => Abs(a[0])),
        (new("sqrt", 1, 1, "sqrt(x): square root"), (a, n) => Float(a[0], Math.Sqrt)),
        (new("log", 1, 1, "log(x): natural logarithm"), (a, n) => Float(a[0], Math.Log)),
        (new("log10", 1, 1, "log10(x): base-10 logarithm"), (a, n) => Float(a[0], Math.Log10)),
        (new("exp", 1, 1, "exp(x): e to the power x"), (a, n) => Float(a[0], Math.Exp)),
        (new("db", 1, 1, "db(x): 10·log10(x), e.g. mW → dBm"), (a, n) => Float(a[0], x => 10 * Math.Log10(x))),
        (new("undb", 1, 1, "undb(x): 10^(x/10), e.g. dBm → mW"), (a, n) => Float(a[0], x => Math.Pow(10, x / 10))),
        (new("round", 1, 2, "round(x, digits): round to a number of decimals (default 0)"), (a, n) => Round(a, n)),
        (new("floor", 1, 1, "floor(x): round down"), (a, n) => Float(a[0], Math.Floor)),
        (new("ceil", 1, 1, "ceil(x): round up"), (a, n) => Float(a[0], Math.Ceiling)),
        (new("min", 2, 9, "min(a, b, …): the smallest, row by row"), (a, n) => MinMax(a, n, true)),
        (new("max", 2, 9, "max(a, b, …): the largest, row by row"), (a, n) => MinMax(a, n, false)),
        (new("where", 3, 3, "where(condition, a, b): a where the condition holds, else b"), (a, n) => Ops.Where(a[0], a[1], a[2], n)),
        (new("num", 1, 1, "num(x): as a number (yes/no → 1/0, text → number or blank)"), (a, n) => Num(a[0])),
        (new("str", 1, 1, "str(x): as text, e.g. str(band) + \"/\" + str(temp_C)"), (a, n) => Text(a[0])),
        (new("missing", 1, 1, "missing(x): yes where x is blank"), (a, n) => Missing(a[0])),
        (new("fill", 2, 2, "fill(x, value): x with blanks replaced by value"), (a, n) => Fill(a[0], a[1], n)),
        (new("year", 1, 1, "year(date)"), (a, n) => DatePart(a[0], "year", d => d.Year)),
        (new("month", 1, 1, "month(date): 1–12"), (a, n) => DatePart(a[0], "month", d => d.Month)),
        (new("day", 1, 1, "day(date): day of the month"), (a, n) => DatePart(a[0], "day", d => d.Day)),
        (new("hour", 1, 1, "hour(date): 0–23"), (a, n) => DatePart(a[0], "hour", d => d.Hour)),
    ];

    public static readonly IReadOnlyDictionary<string, CalcFunction> Table =
        All.ToDictionary(f => f.Info.Name, f => f.Info);

    private static readonly Dictionary<string, Impl> Impls = All.ToDictionary(f => f.Info.Name, f => f.Fn);

    public static IReadOnlyList<CalcFunction> InOrder { get; } = All.Select(f => f.Info).ToList();

    public static V Call(string name, IReadOnlyList<V> args, int n) => Impls[name](args, n);

    private static V Abs(V v) => v switch
    {
        Scalar { Value: long l } => new Scalar(Math.Abs(l)),
        Scalar { Value: double d } => new Scalar(Math.Abs(d)),
        Scalar { Value: bool b } => new Scalar(b ? 1L : 0L),
        NumV x => new NumV(x.A.Select(Math.Abs).ToArray(), x.IsInt) { IsArray = x.IsArray },
        BoolV b => b,
        DeltaV d => new DeltaV(d.Days.Select(Math.Abs).ToArray()),
        _ => throw new PyTypeError("bad operand type for abs()"),
    };

    /// <summary>A numpy ufunc with a float result.</summary>
    private static V Float(V v, Func<double, double> f)
    {
        if (v is Scalar s)
            return Ops.ScalarNum(s.Value) is { } d ? new Scalar(f(d)) : throw new PyTypeError("ufunc not supported for the input types");
        var x = Ops.AsNum(v) ?? throw new PyTypeError("ufunc not supported for the input types");
        return new NumV(x.A.Select(f).ToArray(), false) { IsArray = v.IsArray };
    }

    /// <summary>np.round: multiply by 10^digits, round half to even, divide.</summary>
    private static V Round(IReadOnlyList<V> args, int n)
    {
        var digits = 0L;
        if (args.Count > 1)
        {
            digits = args[1] switch
            {
                Scalar { Value: long l } => l,
                Scalar { Value: bool b } => b ? 1 : 0,
                Scalar { Value: double d } when !double.IsNaN(d) && !double.IsInfinity(d) => (long)Math.Truncate(d),
                Scalar { Value: string str } when long.TryParse(str.Trim(), out var p) => p,
                Scalar { Value: string } => throw new PyValueError("invalid literal for int()"),
                Scalar { Value: double } => throw new PyValueError("cannot convert float NaN to integer"),
                _ => throw new PyTypeError("only length-1 arrays can be converted to Python scalars"),
            };
        }
        double R(double x)
        {
            if (digits >= 0)
            {
                var f = Math.Pow(10, digits);
                return Math.Round(x * f, MidpointRounding.ToEven) / f;
            }
            var g = Math.Pow(10, -digits);
            return Math.Round(x / g, MidpointRounding.ToEven) * g;
        }
        switch (args[0])
        {
            case Scalar { Value: long l }:
                return digits >= 0 ? new Scalar(l) : new Scalar((long)R(l));
            case Scalar s when Ops.ScalarNum(s.Value) is { } d:
                return new Scalar(R(d));
            case NumV x:
                if (x.IsInt && digits >= 0) return x;
                return new NumV(x.A.Select(R).ToArray(), x.IsInt) { IsArray = x.IsArray };
            case BoolV b:
                return b;
            default:
                throw new PyTypeError("round not supported for the input types");
        }
    }

    /// <summary>functools.reduce(np.fmin / np.fmax): row by row, ignoring blanks.</summary>
    private static V MinMax(IReadOnlyList<V> args, int n, bool min)
    {
        var acc = args[0];
        foreach (var next in args.Skip(1)) acc = Fm(acc, next, n, min);
        return acc;
    }

    private static V Fm(V a, V b, int n, bool min)
    {
        double F(double x, double y)
        {
            if (double.IsNaN(x)) return y;
            if (double.IsNaN(y)) return x;
            return min ? Math.Min(x, y) : Math.Max(x, y);
        }
        if (a is Scalar sa && b is Scalar sb)
        {
            if (Ops.ScalarNum(sa.Value) is not { } x || Ops.ScalarNum(sb.Value) is not { } y)
                throw new PyTypeError("ufunc not supported for the input types");
            var r = F(x, y);
            return sa.Value is long or bool && sb.Value is long or bool ? new Scalar((long)r) : new Scalar(r);
        }
        var na = Ops.AsNum(Ops.Broadcast(a, n)) ?? throw new PyTypeError("ufunc not supported for the input types");
        var nb = Ops.AsNum(Ops.Broadcast(b, n)) ?? throw new PyTypeError("ufunc not supported for the input types");
        return new NumV(na.A.Select((x, i) => F(x, nb.A[i])).ToArray(), na.IsInt && nb.IsInt) { IsArray = a.IsArray && b.IsArray };
    }

    /// <summary>num(): bools → 1/0, text → number or blank (pd.to_numeric errors="coerce").</summary>
    private static V Num(V v)
    {
        switch (v)
        {
            case Scalar s:
                if (Ops.ScalarNum(s.Value) is { } d) return new Scalar(d);
                return new Scalar(s.Value is string str && Ops.ParseFloat(str, out var p) ? p : double.NaN);
            case NumV x:
                return x;
            case BoolV b:
                return new NumV(b.A.Select(x => x ? 1.0 : 0.0).ToArray(), false);
            case TextV t:
            {
                var r = new double[t.A.Length];
                var allInt = true;
                for (var i = 0; i < r.Length; i++)
                {
                    if (t.A[i] is { } txt && Ops.ParseFloat(txt, out var val) && !double.IsInfinity(val))
                    {
                        r[i] = val;
                        if (double.IsNaN(val) || txt.Trim().TrimStart('+', '-').Any(c => !char.IsAsciiDigit(c))) allInt = false;
                    }
                    else
                    {
                        r[i] = double.NaN;
                        allInt = false;
                    }
                }
                return new NumV(r, allInt && r.Length > 0);
            }
            case DateV dt:
                return new NumV(dt.A.Select(x => x is { } d ? (d - DateTime.UnixEpoch).Ticks * 100.0 : double.NaN).ToArray(), false);
            case DeltaV dl:
                return new NumV(dl.Days.Select(x => x * 86400e9).ToArray(), false);
            default:
                throw new PyTypeError("num");
        }
    }

    /// <summary>str(): display keys (blanks stay blank) of a column, or format_value of a scalar.</summary>
    private static V Text(V v)
    {
        if (v is Scalar s) return new Scalar(Ops.ScalarText(s.Value));
        string?[] r;
        switch (v)
        {
            case NumV x:
                r = x.A.Select(d => double.IsNaN(d) ? null : Keys.FormatNumber(d)).ToArray();
                break;
            case BoolV b:
                r = b.A.Select(x => (string?)Keys.FormatBool(x)).ToArray();
                break;
            case TextV t:
                r = t.A;
                break;
            case DateV d:
                var keys = Keys.Of(Column.FromDates("", d.A));
                r = keys.Select((k, i) => d.A[i] is null ? null : k).ToArray();
                break;
            case DeltaV dl:
                r = dl.Days.Select(x => double.IsNaN(x) ? null : TimeSpan.FromDays(x).ToString()).ToArray();
                break;
            default:
                throw new PyTypeError("str");
        }
        return new TextV(r, true);
    }

    private static V Missing(V v) => v switch
    {
        Scalar s => new Scalar(s.Value is double d && double.IsNaN(d)),
        NumV x => new BoolV(x.A.Select(double.IsNaN).ToArray()),
        BoolV b => new BoolV(new bool[b.A.Length]),
        TextV t => new BoolV(t.A.Select(x => x is null).ToArray()),
        DateV d => new BoolV(d.A.Select(x => x is null).ToArray()),
        DeltaV dl => new BoolV(dl.Days.Select(double.IsNaN).ToArray()),
        _ => throw new PyTypeError("missing"),
    };

    private static V Fill(V x, V value, int n)
    {
        if (x is Scalar s) return s.Value is double d && double.IsNaN(d) ? value : x;
        switch (x)
        {
            case NumV num when Ops.AsNum(Ops.Broadcast(value, n)) is { } fill:
                return new NumV(num.A.Select((v, i) => double.IsNaN(v) ? fill.A[i] : v).ToArray(), num.IsInt) { IsArray = x.IsArray };
            case TextV t when Ops.Broadcast(value, n) is TextV fill:
                return new TextV(t.A.Select((v, i) => v ?? fill.A[i]).ToArray(), t.IsObject) { IsArray = x.IsArray };
            case DateV dt when value is DateV fill:
                return new DateV(dt.A.Select((v, i) => v ?? fill.A[i]).ToArray());
            case BoolV:
                return x;
            default:
                throw new PyTypeError("Invalid value for dtype");
        }
    }

    private static V DatePart(V v, string part, Func<DateTime, int> f)
    {
        if (v is not DateV d) throw new CalcError($"{part}() needs a date field");
        return new NumV(d.A.Select(x => x is { } t ? f(t) : double.NaN).ToArray(), false);
    }
}
