using System.Globalization;
using DataScene.Core.Data;
using DataScene.Core.Pipeline;

namespace DataScene.Core.Calc;

/// <summary>Python TypeError / ValueError raised while computing: callers reword them for the user.</summary>
internal sealed class PyTypeError(string message) : Exception(message);

internal sealed class PyValueError(string message) : Exception(message);

/// <summary>Any other Python error (ZeroDivisionError, …): shown as "Can't calculate this: {message}".</summary>
internal sealed class PyError(string message) : Exception(message);

/// <summary>
/// A value during evaluation: a Python scalar or a column (pandas Series, or a numpy array when it comes from
/// where() / a if c else b).
/// </summary>
internal abstract class V
{
    /// <summary>A numpy array rather than a pandas Series (only results of where).</summary>
    public bool IsArray { get; init; }
}

/// <summary>A Python scalar: long, double (NaN for None), bool or string.</summary>
internal sealed class Scalar(object value) : V
{
    public object Value { get; } = value;
}

internal sealed class NumV(double[] a, bool isInt) : V
{
    public double[] A { get; } = a;

    /// <summary>int64: whole numbers, never NaN.</summary>
    public bool IsInt { get; } = isInt;
}

internal sealed class BoolV(bool[] a) : V
{
    public bool[] A { get; } = a;
}

/// <summary>Text; IsObject = pandas object dtype (e.g. str() results), else the str dtype.</summary>
internal sealed class TextV(string?[] a, bool isObject) : V
{
    public string?[] A { get; } = a;
    public bool IsObject { get; } = isObject;
}

internal sealed class DateV(DateTime?[] a) : V
{
    public DateTime?[] A { get; } = a;
}

/// <summary>Timedeltas, in days (NaN = NaT).</summary>
internal sealed class DeltaV(double[] days) : V
{
    public double[] Days { get; } = days;
}

internal static class Ops
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly Dictionary<string, string> OpWords = new()
    {
        ["+"] = "add", ["-"] = "subtract", ["*"] = "multiply", ["/"] = "divide", ["//"] = "divide",
        ["%"] = "take the remainder of", ["**"] = "raise",
    };

    // ---- conversions -----------------------------------------------------------------------------------

    public static V FromColumn(Column c) => c.Kind switch
    {
        ColumnKind.Number => new NumV(c.Numbers!, c.IsInteger && !c.Numbers!.Any(double.IsNaN)),
        ColumnKind.Date => new DateV(c.Dates!),
        ColumnKind.Text => new TextV(c.Texts!, false),
        _ => new BoolV(c.Bools!.Select(b => b ?? false).ToArray()),
    };

    /// <summary>Python calc._as_column: the final value as a column of n rows.</summary>
    public static Column ToColumn(V v, int n, string name)
    {
        v = Broadcast(v, n, forResult: true);
        switch (v)
        {
            case NumV num:
                if (num.IsInt) return Column.FromNumbers(name, num.A, true);
                return Column.FromNumbers(name, num.A.Select(x => double.IsInfinity(x) ? double.NaN : x).ToArray());
            case BoolV b:
                return Column.FromBools(name, b.A.Select(x => (bool?)x).ToArray());
            case DateV d:
                return Column.FromDates(name, d.A);
            case DeltaV dl:
                return Column.FromNumbers(name, dl.Days.Select(x => double.IsInfinity(x) ? double.NaN : x).ToArray());
            case TextV t:
                if (t.IsObject && TryNumeric(t.A, out var nums, out var isInt)) return Column.FromNumbers(name, nums, isInt);
                return Column.FromTexts(name, t.A);
            default:
                throw new InvalidOperationException();
        }
    }

    /// <summary>pd.to_numeric on an object column: only when every non-blank value is a number.</summary>
    private static bool TryNumeric(string?[] a, out double[] nums, out bool isInt)
    {
        nums = new double[a.Length];
        isInt = true;
        var any = false;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] is null)
            {
                nums[i] = double.NaN;
                isInt = false;
                continue;
            }
            if (!ParseFloat(a[i]!, out var d) || double.IsNaN(d)) return false;
            any = true;
            nums[i] = d;
            if (!IsIntLiteral(a[i]!)) isInt = false;
        }
        return any;
    }

    private static bool IsIntLiteral(string s)
    {
        var t = s.Trim();
        if (t.StartsWith('+') || t.StartsWith('-')) t = t[1..];
        return t.Length > 0 && t.All(char.IsAsciiDigit);
    }

    /// <summary>Python float(text).</summary>
    public static bool ParseFloat(string s, out double d)
    {
        var t = s.Trim();
        var lower = t.ToLowerInvariant().TrimStart('+', '-');
        if (lower is "inf" or "infinity" or "nan")
        {
            d = lower == "nan" ? double.NaN : t.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity;
            return true;
        }
        if (t.Length == 0 || t.Any(c => !(char.IsAsciiDigit(c) || c is '.' or 'e' or 'E' or '+' or '-' or '_')))
        {
            d = 0;
            return false;
        }
        return double.TryParse(t.Replace("_", ""), NumberStyles.Float, Inv, out d);
    }

    public static bool IsScalar(V v) => v is Scalar;

    public static bool IsNaNScalar(V v) => v is Scalar { Value: double d } && double.IsNaN(d);

    /// <summary>A scalar as a column of n rows (pandas broadcasting); columns pass through.</summary>
    public static V Broadcast(V v, int n, bool forResult = false)
    {
        if (v is not Scalar s) return v;
        return s.Value switch
        {
            long l => new NumV(Enumerable.Repeat((double)l, n).ToArray(), true) { IsArray = true },
            double d => new NumV(Enumerable.Repeat(d, n).ToArray(), false) { IsArray = true },
            bool b => new BoolV(Enumerable.Repeat(b, n).ToArray()) { IsArray = true },
            string str => new TextV(Enumerable.Repeat<string?>(str, n).ToArray(), false) { IsArray = true },
            _ => throw new PyTypeError("unsupported value"),
        };
    }

    /// <summary>A number column view (bools as 0/1), or null when the value is not numeric.</summary>
    public static NumV? AsNum(V v) => v switch
    {
        NumV n => n,
        BoolV b => new NumV(b.A.Select(x => x ? 1.0 : 0.0).ToArray(), true) { IsArray = b.IsArray },
        _ => null,
    };

    public static double? ScalarNum(object o) => o switch
    {
        long l => l,
        double d => d,
        bool b => b ? 1 : 0,
        _ => null,
    };

    // ---- truth values ------------------------------------------------------------------------------------

    /// <summary>Python calc._bool: a Series → fillna(False).astype(bool); a numpy array → astype(bool); a scalar → bool().</summary>
    public static V Truth(V v)
    {
        switch (v)
        {
            case Scalar s:
                return new Scalar(ScalarTruth(s.Value));
            case BoolV b:
                return b;
            case NumV n:
                return new BoolV(n.A.Select(x => v.IsArray ? x != 0 : x != 0 && !double.IsNaN(x)).ToArray()) { IsArray = v.IsArray };
            case TextV t:
                return new BoolV(t.A.Select(x => x is null ? v.IsArray : x.Length > 0).ToArray()) { IsArray = v.IsArray };
            case DateV d:
                return new BoolV(d.A.Select(x => x is not null).ToArray()) { IsArray = v.IsArray };
            case DeltaV dl:
                return new BoolV(dl.Days.Select(x => x != 0 && !double.IsNaN(x)).ToArray()) { IsArray = v.IsArray };
            default:
                throw new InvalidOperationException();
        }
    }

    public static bool ScalarTruth(object o) => o switch
    {
        bool b => b,
        long l => l != 0,
        double d => d != 0,  // NaN is truthy in Python
        string s => s.Length > 0,
        _ => true,
    };

    public static V And(V a, V b) => Logic(a, b, (x, y) => x & y);

    public static V Or(V a, V b) => Logic(a, b, (x, y) => x | y);

    private static V Logic(V a, V b, Func<bool, bool, bool> f)
    {
        if (a is Scalar { Value: bool x } && b is Scalar { Value: bool y }) return new Scalar(f(x, y));
        var n = Math.Max(Len(a), Len(b));
        var ab = (BoolV)Truth(Broadcast(a, n));
        var bb = (BoolV)Truth(Broadcast(b, n));
        return new BoolV(ab.A.Zip(bb.A, f).ToArray()) { IsArray = a.IsArray && b.IsArray };
    }

    public static V Not(V v)
    {
        if (v is Scalar s) return new Scalar(!ScalarTruth(s.Value));
        var b = (BoolV)Truth(v);
        return new BoolV(b.A.Select(x => !x).ToArray()) { IsArray = v.IsArray };
    }

    public static int Len(V v) => v switch
    {
        NumV n => n.A.Length,
        BoolV b => b.A.Length,
        TextV t => t.A.Length,
        DateV d => d.A.Length,
        DeltaV dl => dl.Days.Length,
        _ => 0,
    };

    // ---- arithmetic ----------------------------------------------------------------------------------------

    public static V Arith(string op, V a, V b, int n)
    {
        if (a is Scalar sa && b is Scalar sb) return ScalarArith(op, sa.Value, sb.Value);
        var isArray = a.IsArray && b.IsArray;
        a = Broadcast(a, n);
        b = Broadcast(b, n);
        if (AsNum(a) is { } x && AsNum(b) is { } y) return NumArith(op, x, y, isArray);
        if (a is TextV ta && b is TextV tb && op == "+")
        {
            var r = new string?[n];
            for (var i = 0; i < n; i++) r[i] = ta.A[i] is null || tb.A[i] is null ? null : ta.A[i] + tb.A[i];
            return new TextV(r, ta.IsObject || tb.IsObject) { IsArray = isArray };
        }
        if (a is DateV da && b is DateV db && op == "-")
        {
            var r = new double[n];
            for (var i = 0; i < n; i++)
                r[i] = da.A[i] is { } d1 && db.A[i] is { } d2 ? (d1 - d2).TotalDays : double.NaN;
            return new DeltaV(r);
        }
        if (a is DateV dd && b is DeltaV dt && op is "+" or "-")
            return new DateV(dd.A.Select((d, i) => d is null || double.IsNaN(dt.Days[i]) ? null
                                                   : (DateTime?)d.Value.AddDays(op == "+" ? dt.Days[i] : -dt.Days[i])).ToArray());
        if (a is DeltaV d0 && b is DateV d3 && op == "+")
            return new DateV(d3.A.Select((d, i) => d is null || double.IsNaN(d0.Days[i]) ? null : (DateTime?)d.Value.AddDays(d0.Days[i])).ToArray());
        if (a is DeltaV e1 && b is DeltaV e2 && op is "+" or "-")
            return new DeltaV(e1.Days.Select((x1, i) => op == "+" ? x1 + e2.Days[i] : x1 - e2.Days[i]).ToArray());
        throw new PyTypeError("unsupported operand types");
    }

    private static NumV NumArith(string op, NumV x, NumV y, bool isArray)
    {
        var n = x.A.Length;
        var r = new double[n];
        var isInt = x.IsInt && y.IsInt;
        switch (op)
        {
            case "+":
                for (var i = 0; i < n; i++) r[i] = x.A[i] + y.A[i];
                break;
            case "-":
                for (var i = 0; i < n; i++) r[i] = x.A[i] - y.A[i];
                break;
            case "*":
                for (var i = 0; i < n; i++) r[i] = x.A[i] * y.A[i];
                break;
            case "/":
                for (var i = 0; i < n; i++) r[i] = x.A[i] / y.A[i];
                isInt = false;
                break;
            case "//":
                if (isInt && y.A.Any(v => v == 0))
                {
                    for (var i = 0; i < n; i++)
                        r[i] = y.A[i] == 0 ? (x.A[i] == 0 ? double.NaN : x.A[i] > 0 ? double.PositiveInfinity : double.NegativeInfinity)
                                           : Math.Floor(x.A[i] / y.A[i]);
                    isInt = false;
                }
                else
                {
                    for (var i = 0; i < n; i++) r[i] = isInt ? IntFloorDiv(x.A[i], y.A[i]) : FloorDiv(x.A[i], y.A[i]);
                }
                break;
            case "%":
                if (isInt && y.A.Any(v => v == 0))
                {
                    for (var i = 0; i < n; i++) r[i] = y.A[i] == 0 ? double.NaN : Mod(x.A[i], y.A[i]);
                    isInt = false;
                }
                else
                {
                    for (var i = 0; i < n; i++) r[i] = Mod(x.A[i], y.A[i]);
                }
                break;
            case "**":
                if (isInt && y.A.Any(v => v < 0))
                    throw new PyValueError("Integers to negative integer powers are not allowed.");
                for (var i = 0; i < n; i++) r[i] = isInt ? IntPow(x.A[i], y.A[i]) : Math.Pow(x.A[i], y.A[i]);
                break;
        }
        return new NumV(r, isInt) { IsArray = isArray };
    }

    private static double IntFloorDiv(double a, double b)
    {
        var la = (long)a;
        var lb = (long)b;
        var q = la / lb;
        if ((la % lb != 0) && ((la < 0) != (lb < 0))) q--;
        return q;
    }

    private static double IntPow(double a, double b)
    {
        long result = 1, bas = (long)a, e = (long)b;
        while (e > 0)
        {
            if ((e & 1) == 1) result = unchecked(result * bas);
            bas = unchecked(bas * bas);
            e >>= 1;
        }
        return result;
    }

    /// <summary>numpy / Python float floor division (via divmod).</summary>
    public static double FloorDiv(double a, double b)
    {
        if (b == 0) return a / b;
        var mod = a % b;  // C fmod
        var div = (a - mod) / b;
        if (mod != 0 && (b < 0) != (mod < 0)) div -= 1;
        double floordiv;
        if (div != 0)
        {
            floordiv = Math.Floor(div);
            if (div - floordiv > 0.5) floordiv += 1;
        }
        else floordiv = Math.CopySign(0, a / b);
        return floordiv;
    }

    /// <summary>Python modulo: the result has the sign of the divisor.</summary>
    public static double Mod(double a, double b)
    {
        if (b == 0) return double.NaN;
        var mod = a % b;
        if (mod != 0)
        {
            if ((b < 0) != (mod < 0)) mod += b;
        }
        else mod = Math.CopySign(0, b);
        return mod;
    }

    private static V ScalarArith(string op, object a, object b)
    {
        if (a is string sa && b is string sb)
            return op == "+" ? new Scalar(sa + sb) : throw new PyTypeError("unsupported operand type(s) for str");
        if (a is string s1 && b is long or bool && op == "*") return new Scalar(string.Concat(Enumerable.Repeat(s1, (int)Math.Max(0, (long)ScalarNum(b)!))));
        if (b is string s2 && a is long or bool && op == "*") return new Scalar(string.Concat(Enumerable.Repeat(s2, (int)Math.Max(0, (long)ScalarNum(a)!))));
        var x = ScalarNum(a);
        var y = ScalarNum(b);
        if (x is null || y is null) throw new PyTypeError("unsupported operand type(s)");
        var ints = a is long or bool && b is long or bool;
        double xv = x.Value, yv = y.Value;
        switch (op)
        {
            case "+": return ints ? IntOrFloat(xv + yv) : new Scalar(xv + yv);
            case "-": return ints ? IntOrFloat(xv - yv) : new Scalar(xv - yv);
            case "*": return ints ? IntOrFloat(xv * yv) : new Scalar(xv * yv);
            case "/":
                if (yv == 0) throw new PyError(ints ? "division by zero" : "float division by zero");
                return new Scalar(xv / yv);
            case "//":
                if (yv == 0) throw new PyError(ints ? "integer division or modulo by zero" : "float floor division by zero");
                return ints ? new Scalar((long)IntFloorDiv(xv, yv)) : new Scalar(FloorDiv(xv, yv));
            case "%":
                if (yv == 0) throw new PyError(ints ? "integer modulo by zero" : "float modulo");
                return ints ? new Scalar((long)Mod(xv, yv)) : new Scalar(Mod(xv, yv));
            default:  // **
                if (ints && yv >= 0) return IntOrFloat(Math.Pow(xv, yv));
                if (xv == 0 && yv < 0) throw new PyError("0.0 cannot be raised to a negative power");
                return new Scalar(Math.Pow(xv, yv));
        }
    }

    private static Scalar IntOrFloat(double v) =>
        Math.Abs(v) < 9.2e18 ? new Scalar((long)v) : new Scalar(v);

    public static V Negate(V v) => v switch
    {
        Scalar { Value: long l } => new Scalar(-l),
        Scalar { Value: double d } => new Scalar(-d),
        Scalar { Value: bool b } => new Scalar(b ? -1L : 0L),
        NumV n => new NumV(n.A.Select(x => -x).ToArray(), n.IsInt) { IsArray = n.IsArray },
        DeltaV d => new DeltaV(d.Days.Select(x => -x).ToArray()),
        _ => throw new PyTypeError("bad operand type for unary -"),
    };

    // ---- comparisons ---------------------------------------------------------------------------------------

    public static V Compare(string op, V a, V b, int n)
    {
        if (a is Scalar sa && b is Scalar sb) return new Scalar(ScalarCompare(op, sa.Value, sb.Value));
        var isArray = a.IsArray && b.IsArray;
        // A text scalar against dates is read as a date (pandas parses it).
        if (a is DateV && b is Scalar { Value: string s1 }) b = new Scalar(ParseDate(s1));
        if (b is DateV && a is Scalar { Value: string s2 }) a = new Scalar(ParseDate(s2));
        var r = new bool[n];
        if (a is DateV || b is DateV || (a is Scalar { Value: DateTime }) || (b is Scalar { Value: DateTime }))
        {
            var da = DateArray(a, n);
            var db = DateArray(b, n);
            if (da is null || db is null) return Mismatch(op, n, isArray);
            for (var i = 0; i < n; i++)
                r[i] = da[i] is { } x && db[i] is { } y ? Cmp(op, x.CompareTo(y)) : op == "!=";
            return new BoolV(r) { IsArray = isArray };
        }
        a = Broadcast(a, n);
        b = Broadcast(b, n);
        if (AsNum(a) is { } na && AsNum(b) is { } nb)
        {
            for (var i = 0; i < n; i++)
            {
                double x = na.A[i], y = nb.A[i];
                r[i] = double.IsNaN(x) || double.IsNaN(y) ? op == "!=" : Cmp(op, x.CompareTo(y));
            }
            return new BoolV(r) { IsArray = isArray };
        }
        if (a is TextV ta && b is TextV tb)
        {
            for (var i = 0; i < n; i++)
                r[i] = ta.A[i] is { } x && tb.A[i] is { } y ? Cmp(op, string.CompareOrdinal(x, y)) : op == "!=";
            return new BoolV(r) { IsArray = isArray };
        }
        if (a is DeltaV ea && b is DeltaV eb)
        {
            for (var i = 0; i < n; i++)
                r[i] = double.IsNaN(ea.Days[i]) || double.IsNaN(eb.Days[i]) ? op == "!=" : Cmp(op, ea.Days[i].CompareTo(eb.Days[i]));
            return new BoolV(r);
        }
        return Mismatch(op, n, isArray);
    }

    private static object ParseDate(string s) =>
        DateTime.TryParse(s, Inv, DateTimeStyles.None, out var d) ? d : throw new PyTypeError("Invalid comparison");

    private static DateTime?[]? DateArray(V v, int n) => v switch
    {
        DateV d => d.A,
        Scalar { Value: DateTime t } => Enumerable.Repeat<DateTime?>(t, n).ToArray(),
        _ => null,
    };

    private static BoolV Mismatch(string op, int n, bool isArray)
    {
        if (op is "==" or "!=") return new BoolV(Enumerable.Repeat(op == "!=", n).ToArray()) { IsArray = isArray };
        throw new PyTypeError("Invalid comparison");
    }

    private static bool Cmp(string op, int c) => op switch
    {
        "==" => c == 0,
        "!=" => c != 0,
        "<" => c < 0,
        "<=" => c <= 0,
        ">" => c > 0,
        _ => c >= 0,
    };

    private static bool ScalarCompare(string op, object a, object b)
    {
        if (ScalarNum(a) is { } x && ScalarNum(b) is { } y)
            return double.IsNaN(x) || double.IsNaN(y) ? op == "!=" : Cmp(op, x.CompareTo(y));
        if (a is string sa && b is string sb) return Cmp(op, string.CompareOrdinal(sa, sb));
        if (op is "==" or "!=") return op == "!=";
        throw new PyTypeError("'<' not supported");
    }

    /// <summary>Series.isin(choices); a blank matches a None choice.</summary>
    public static BoolV IsIn(V left, IReadOnlyList<V> choices)
    {
        var nums = new HashSet<double>();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        var bools = new HashSet<bool>();
        var nan = false;
        foreach (var c in choices)
        {
            if (c is not Scalar s) continue;
            switch (s.Value)
            {
                case double d when double.IsNaN(d): nan = true; break;
                case bool b: bools.Add(b); nums.Add(b ? 1 : 0); break;
                case long l: nums.Add(l); break;
                case double d: nums.Add(d); break;
                case string str: texts.Add(str); break;
            }
        }
        var r = left switch
        {
            NumV n => n.A.Select(x => double.IsNaN(x) ? nan : nums.Contains(x)).ToArray(),
            BoolV b => b.A.Select(x => bools.Contains(x) || nums.Contains(x ? 1 : 0)).ToArray(),
            TextV t => t.A.Select(x => x is null ? nan : texts.Contains(x)).ToArray(),
            DateV d => d.A.Select(x => x is null ? nan : texts.Any(s => DateTime.TryParse(s, Inv, DateTimeStyles.None, out var p) && p == x)).ToArray(),
            _ => new bool[Len(left)],
        };
        return new BoolV(r);
    }

    // ---- where -----------------------------------------------------------------------------------------------

    /// <summary>Python calc._where: np.where(cond, a, b) with numpy's type promotion.</summary>
    public static V Where(V cond, V a, V b, int n)
    {
        bool[] c;
        if (cond is Scalar sc) c = Enumerable.Repeat(ScalarTruth(sc.Value), n).ToArray();
        else c = ((BoolV)Truth(cond)).A;  // a Series: fillna(False); an array: plain truth (Truth handles both)

        var kindA = Family(a);
        var kindB = Family(b);
        var ab = Broadcast(a, n);
        var bb = Broadcast(b, n);
        if (kindA == "bool" && kindB == "bool")
        {
            var x = ((BoolV)ab).A;
            var y = ((BoolV)bb).A;
            return new BoolV(c.Select((k, i) => k ? x[i] : y[i]).ToArray()) { IsArray = true };
        }
        if (kindA is "num" or "bool" && kindB is "num" or "bool")
        {
            var x = AsNum(ab)!;
            var y = AsNum(bb)!;
            return new NumV(c.Select((k, i) => k ? x.A[i] : y.A[i]).ToArray(), x.IsInt && y.IsInt) { IsArray = true };
        }
        if (kindA == "object" || kindB == "object")
        {
            var x = ObjectTexts(ab, n);
            var y = ObjectTexts(bb, n);
            if (x is null || y is null) throw new PyTypeError("cannot promote");
            return new TextV(c.Select((k, i) => k ? x[i] : y[i]).ToArray(), true) { IsArray = true };
        }
        if (kindA == "str" && kindB == "str")
        {
            var x = ((TextV)ab).A;
            var y = ((TextV)bb).A;
            return new TextV(c.Select((k, i) => k ? x[i] : y[i]).ToArray(), false) { IsArray = true };
        }
        if (kindA == "date" && kindB == "date")
        {
            var x = ((DateV)ab).A;
            var y = ((DateV)bb).A;
            return new DateV(c.Select((k, i) => k ? x[i] : y[i]).ToArray()) { IsArray = true };
        }
        if (kindA == "delta" && kindB == "delta")
        {
            var x = ((DeltaV)ab).Days;
            var y = ((DeltaV)bb).Days;
            return new DeltaV(c.Select((k, i) => k ? x[i] : y[i]).ToArray()) { IsArray = true };
        }
        throw new PyTypeError("The DType could not be promoted");
    }

    /// <summary>numpy dtype family: num, bool, str (unicode array/scalar), object (text Series), date, delta.</summary>
    private static string Family(V v) => v switch
    {
        Scalar { Value: string } => "str",
        Scalar { Value: bool } => "bool",
        Scalar => "num",
        NumV => "num",
        BoolV => "bool",
        TextV t => t.IsObject || !t.IsArray ? "object" : "str",
        DateV => "date",
        _ => "delta",
    };

    /// <summary>Values of an object array: Python str() of each, null for NaN/None.</summary>
    private static string?[]? ObjectTexts(V v, int n) => v switch
    {
        TextV t => t.A,
        NumV num => num.A.Select(x => double.IsNaN(x) ? null : num.IsInt ? Py.IntText(x) : Py.FloatRepr(x)).ToArray(),
        BoolV b => b.A.Select(x => (string?)Keys.FormatBool(x)).ToArray(),
        _ => null,
    };

    public static string ScalarText(object o) => o switch
    {
        long l => l.ToString(Inv),
        double d => Keys.FormatNumber(d),
        bool b => Keys.FormatBool(b),
        string s => s,
        _ => Convert.ToString(o, Inv) ?? "",
    };
}
