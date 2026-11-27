using DataScene.Core.Data;
using DataScene.Core.Spec;

namespace DataScene.Core.Calc;

/// <summary>
/// Calculated fields: expressions over a dataset's columns, e.g. <c>tx_power_dBm - 20</c> or <c>db(current_mA)</c>.
/// Projects are shared, so an expression never runs arbitrary code: it is parsed and only a whitelist is
/// evaluated (field names, numbers, text, arithmetic, comparisons, and/or/not, <c>a if cond else b</c>,
/// <c>x in ("a", "b")</c> and the functions below). Names that aren't plain identifiers go in backticks.
/// Port of Python core/calc.py, with the same results and messages.
/// </summary>
public static class CalcEngine
{
    public const string OperatorsHelp =
        "+ − * / // % ** · == != < <= > >= · and, or, not · a if condition else b · band in (\"B7\", \"B20\") · None for a blank";

    /// <summary>The functions, in the order the help lists them.</summary>
    public static IReadOnlyList<CalcFunction> Functions => Calc.Functions.InOrder;

    /// <summary>The expression's value for every row. Throws <see cref="CalcError"/> with a message for the user.</summary>
    public static Column Evaluate(string expr, Table table, string name = "")
    {
        if (expr.Trim().Length == 0) throw new CalcError("Write an expression, e.g. tx_power_dBm - 20");
        var (text, quoted) = Tokens.Prepare(expr);
        text = text.Trim();
        Node tree;
        try
        {
            tree = Parser.Parse(text);
        }
        catch (SyntaxErr ex)
        {
            var where = ex.Offset is { } o && o <= text.Length ? $" near character {o}" : "";
            throw new CalcError($"The expression is incomplete or has a syntax error{where}: check brackets, "
                                + "quotes and operators");
        }
        try
        {
            var value = new Evaluator(table, quoted).Eval(tree);
            return Ops.ToColumn(value, table.RowCount, name);
        }
        catch (CalcError)
        {
            throw;
        }
        catch (InsufficientExecutionStackException)
        {
            throw new CalcError("The expression is too deeply nested");
        }
        catch (Exception ex) when (ex is PyTypeError or PyValueError or PyError)
        {
            throw new CalcError($"Can't calculate this: {ex.Message}");
        }
    }

    /// <summary>The field names an expression uses (function names excluded).</summary>
    public static ISet<string> ReferencedFields(string expr) => Tokens.ReferencedFields(expr);

    /// <summary>The expression with every use of field <paramref name="old"/> renamed.</summary>
    public static string RenameField(string expr, string old, string @new) => Tokens.RenameField(expr, old, @new);

    /// <summary>A field name as written in an expression: in backticks unless it is a plain identifier.</summary>
    public static string Quote(string name) => Tokens.Quote(name);

    /// <summary>Why a name can't be used for a new calculated field, or null.</summary>
    public static string? CheckName(string name, IEnumerable<string> taken)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give the field a name";
        if (name.StartsWith("__", StringComparison.Ordinal)) return "Names can't start with __";
        if (name.Contains('`')) return "Names can't contain `";
        if (taken.Contains(name)) return $"There is already a field named {Py.Repr(name)}";
        return null;
    }

    /// <summary>
    /// The table plus one column per calculated field that evaluates, and {name: error} for the others.
    /// Fields are evaluated in order, so a field may use the ones before it.
    /// </summary>
    public static (Table Table, Dictionary<string, string> Errors) Apply(Table table, IReadOnlyList<CalcField> calcs)
    {
        var errors = new Dictionary<string, string>();
        var output = table;
        foreach (var c in calcs)
        {
            if (table.Has(c.Name))
            {
                errors[c.Name] = $"The data already has a field named {Py.Repr(c.Name)}";
                continue;
            }
            var broken = ReferencedFields(c.Expr).Where(errors.ContainsKey).Order(StringComparer.Ordinal).ToList();
            if (broken.Count > 0)
            {
                errors[c.Name] = $"Uses {string.Join(", ", broken)}, which has an error";
                continue;
            }
            try
            {
                output = output.With(Evaluate(c.Expr, output, c.Name));
            }
            catch (CalcError ex)
            {
                errors[c.Name] = ex.Message;
            }
        }
        return (output, errors);
    }
}
