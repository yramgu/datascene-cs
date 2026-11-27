using System.Text;
using System.Text.RegularExpressions;

namespace DataScene.Core.Calc;

/// <summary>An expression that can't be parsed or evaluated, phrased for the user.</summary>
public sealed class CalcError(string message) : Exception(message);

/// <summary>
/// Python calc._tokens: a light tokenizer over the raw expression that finds field names, `quoted names` and
/// strings. Used to list and rename the fields an expression uses, and to replace quoted names before parsing.
/// </summary>
internal static partial class Tokens
{
    public enum Kind { Name, Quoted, String, Other }

    public readonly record struct Token(Kind Kind, string Text, int Start, int End);

    [GeneratedRegex("[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Ident();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentFull();

    public static readonly HashSet<string> Keywords = ["and", "or", "not", "in", "if", "else", "True", "False", "None"];

    public static bool IsIdent(string name) => IdentFull().IsMatch(name);

    public static IEnumerable<Token> Scan(string expr)
    {
        int i = 0, n = expr.Length;
        while (i < n)
        {
            var c = expr[i];
            if (c is '\'' or '"')
            {
                var j = i + 1;
                while (j < n && expr[j] != c) j += expr[j] == '\\' ? 2 : 1;
                var end = Math.Min(j + 1, n);
                yield return new Token(Kind.String, expr[i..end], i, end);
                i = j + 1;
            }
            else if (c == '`')
            {
                var j = expr.IndexOf('`', i + 1);
                if (j < 0) throw new CalcError("A field name in backticks is missing its closing `");
                yield return new Token(Kind.Quoted, expr[(i + 1)..j], i, j + 1);
                i = j + 1;
            }
            else if (Ident().Match(expr, i) is { Success: true } m && m.Index == i)
            {
                var partOfNumber = i > 0 && (char.IsDigit(expr[i - 1]) || expr[i - 1] == '.');  // 1e5, 2.5e-3
                yield return new Token(partOfNumber ? Kind.Other : Kind.Name, m.Value, i, i + m.Length);
                i += m.Length;
            }
            else
            {
                yield return new Token(Kind.Other, c.ToString(), i, i + 1);
                i++;
            }
        }
    }

    /// <summary>Python str.isspace(): false for "".</summary>
    private static bool IsSpace(string s) => s.Length > 0 && s.All(char.IsWhiteSpace);

    public static string Quote(string name) => IsIdent(name) && !Keywords.Contains(name) ? name : $"`{name}`";

    public static ISet<string> ReferencedFields(string expr)
    {
        List<Token> toks;
        try
        {
            toks = Scan(expr).ToList();
        }
        catch (CalcError)
        {
            return new HashSet<string>();
        }
        var output = new HashSet<string>(StringComparer.Ordinal);
        for (var k = 0; k < toks.Count; k++)
        {
            var t = toks[k];
            var next = toks.Skip(k + 1).Cast<Token?>().FirstOrDefault(x => !IsSpace(x!.Value.Text));
            var isCall = t.Kind == Kind.Name && Functions.Table.ContainsKey(t.Text) && next is { Text: "(" };
            if (t.Kind == Kind.Quoted || (t.Kind == Kind.Name && !isCall && !Keywords.Contains(t.Text))) output.Add(t.Text);
        }
        return output;
    }

    public static string RenameField(string expr, string old, string @new)
    {
        var sb = new StringBuilder();
        var pos = 0;
        foreach (var t in Scan(expr))
        {
            if (t.Text == old && t.Kind is Kind.Name or Kind.Quoted)
            {
                sb.Append(expr, pos, t.Start - pos).Append(Quote(@new));
                pos = t.End;
            }
        }
        return sb.Append(expr, pos, expr.Length - pos).ToString();
    }

    /// <summary>Replace `quoted names` with placeholder identifiers the parser can read.</summary>
    public static (string Text, Dictionary<string, string> Quoted) Prepare(string expr)
    {
        var quoted = new Dictionary<string, string>();
        var sb = new StringBuilder();
        var pos = 0;
        foreach (var t in Scan(expr))
        {
            if (t.Kind != Kind.Quoted) continue;
            var ph = $"__q{quoted.Count}";
            quoted[ph] = t.Text;
            sb.Append(expr, pos, t.Start - pos).Append(ph);
            pos = t.End;
        }
        return (sb.Append(expr, pos, expr.Length - pos).ToString(), quoted);
    }
}
