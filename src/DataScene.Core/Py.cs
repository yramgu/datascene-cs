using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace DataScene.Core;

/// <summary>
/// Python-compatible text: repr() of floats and strings, and str()/repr() of JSON values, so that display keys
/// and error messages read exactly as in the Python app.
/// </summary>
public static class Py
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Python repr(float): shortest round-trip digits; scientific below 1e-4 and from 1e16.</summary>
    public static string FloatRepr(double v)
    {
        if (double.IsNaN(v)) return "nan";
        if (double.IsPositiveInfinity(v)) return "inf";
        if (double.IsNegativeInfinity(v)) return "-inf";
        if (v == 0) return double.IsNegative(v) ? "-0.0" : "0.0";

        // "R" in .NET Core 3.0+ is the shortest round-trip form; take its digits and exponent.
        var (negative, digits, exp) = Decompose(v.ToString("R", Inv));
        var sign = negative ? "-" : "";
        if (exp < -4 || exp >= 16)
        {
            var mant = digits.Length == 1 ? digits : digits[0] + "." + digits[1..];
            return $"{sign}{mant}e{(exp < 0 ? "-" : "+")}{Math.Abs(exp):00}";
        }
        string body;
        if (exp < 0) body = "0." + new string('0', -exp - 1) + digits;
        else if (digits.Length <= exp + 1) body = digits + new string('0', exp + 1 - digits.Length) + ".0";
        else body = digits[..(exp + 1)] + "." + digits[(exp + 1)..];
        return sign + body;
    }

    /// <summary>(negative, significant digits without trailing zeros, decimal exponent of the first digit).</summary>
    private static (bool, string, int) Decompose(string shortest)
    {
        var s = shortest;
        var negative = s.StartsWith('-');
        if (negative) s = s[1..];
        var exp = 0;
        var e = s.IndexOfAny(['E', 'e']);
        if (e >= 0)
        {
            exp = int.Parse(s[(e + 1)..], Inv);
            s = s[..e];
        }
        var dot = s.IndexOf('.');
        var intPart = dot >= 0 ? s[..dot] : s;
        var frac = dot >= 0 ? s[(dot + 1)..] : "";
        var all = intPart + frac;
        var lead = 0;
        while (lead < all.Length - 1 && all[lead] == '0') lead++;
        var digits = all[lead..].TrimEnd('0');
        if (digits.Length == 0) digits = "0";
        exp += intPart.Length - 1 - lead;
        return (negative, digits, exp);
    }

    /// <summary>Python str(int(v)) for a whole number (exact digits, no exponent), "0" for -0.0.</summary>
    public static string IntText(double v) =>
        v == 0 ? "0" : new BigInteger(v).ToString(Inv);

    /// <summary>Python repr(str).</summary>
    public static string Repr(string s)
    {
        var quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder(s.Length + 2).Append(quote);
        foreach (var rune in s.EnumerateRunes())
        {
            var c = rune.Value;
            if (c == quote || c == '\\') sb.Append('\\').Append((char)c);
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else if (c < 0x20 || c == 0x7f) sb.Append($"\\x{c:x2}");
            else if (!IsPrintable(rune)) sb.Append(c <= 0xff ? $"\\x{c:x2}" : c <= 0xffff ? $"\\u{c:x4}" : $"\\U{c:x8}");
            else sb.Append(rune.ToString());
        }
        return sb.Append(quote).ToString();
    }

    private static bool IsPrintable(Rune r)
    {
        var cat = Rune.GetUnicodeCategory(r);
        return cat is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator) || r.Value == ' ';
    }

    /// <summary>Python repr() of a value loaded by json.loads (None, True, 3, 12.0, 'x', [...], {...}).</summary>
    public static string Repr(JsonNode? node) => node switch
    {
        null => "None",
        JsonArray a => "[" + string.Join(", ", a.Select(Repr)) + "]",
        JsonObject o => "{" + string.Join(", ", o.Select(kv => Repr(kv.Key) + ": " + Repr(kv.Value))) + "}",
        JsonValue v => ScalarRepr(v),
        _ => node.ToJsonString(),
    };

    /// <summary>Python str() of a value loaded by json.loads.</summary>
    public static string Str(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : Repr(node);

    private static string ScalarRepr(JsonValue v)
    {
        if (v.TryGetValue<string>(out var s)) return Repr(s);
        if (v.TryGetValue<bool>(out var b)) return b ? "True" : "False";
        var raw = v.ToJsonString();
        if (IsJsonInt(raw)) return BigInteger.Parse(raw, Inv).ToString(Inv);
        return FloatRepr(double.Parse(raw, Inv));
    }

    /// <summary>JSON number text without fraction or exponent: Python's json.loads makes it an int.</summary>
    public static bool IsJsonInt(string raw) => raw.All(c => char.IsDigit(c) || c == '-');

    /// <summary>Python's type(x).__name__ for a value loaded by json.loads.</summary>
    public static string TypeName(JsonNode? node) => node switch
    {
        null => "NoneType",
        JsonArray => "list",
        JsonObject => "dict",
        JsonValue v when v.TryGetValue<string>(out _) => "str",
        JsonValue v when v.TryGetValue<bool>(out _) => "bool",
        JsonValue v => IsJsonInt(v.ToJsonString()) ? "int" : "float",
        _ => "object",
    };

    /// <summary>Python truthiness of a value loaded by json.loads.</summary>
    public static bool Truthy(JsonNode? node) => node switch
    {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v => double.Parse(v.ToJsonString(), Inv) != 0,
        _ => true,
    };

    /// <summary>Python repr of a list of strings, e.g. ['a', 'b'].</summary>
    public static string ListRepr(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(Repr)) + "]";
}
