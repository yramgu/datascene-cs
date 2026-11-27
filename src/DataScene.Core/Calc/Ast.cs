namespace DataScene.Core.Calc;

/// <summary>The parts of Python's ast that a calculated field can contain (or that must be rejected by name).</summary>
internal abstract record Node;

internal sealed record NameNode(string Id) : Node;

/// <summary>A literal: long, double, bool, string, null (None); or a rejected literal (bytes, complex, ...).</summary>
internal sealed record ConstantNode(object? Value, string? RejectedRepr = null) : Node;

internal sealed record BinOpNode(string Op, Node Left, Node Right) : Node;

/// <summary>Op: "not", "-", "+", "~".</summary>
internal sealed record UnaryOpNode(string Op, Node Operand) : Node;

/// <summary>Op: "and" or "or".</summary>
internal sealed record BoolOpNode(string Op, IReadOnlyList<Node> Values) : Node;

/// <summary>Ops: == != &lt; &lt;= &gt; &gt;= in "not in" is "is not".</summary>
internal sealed record CompareNode(Node Left, IReadOnlyList<string> Ops, IReadOnlyList<Node> Comparators) : Node;

internal sealed record IfExpNode(Node Test, Node Body, Node OrElse) : Node;

internal sealed record CallNode(Node Func, IReadOnlyList<Node> Args, int KeywordCount) : Node;

internal sealed record AttributeNode(Node Value, string Attr) : Node;

/// <summary>Tuple or list display.</summary>
internal sealed record SequenceNode(bool IsList, IReadOnlyList<Node> Elts) : Node;

/// <summary>A construct that is never allowed, named as Python's ast names it (Subscript, Lambda, Dict, ...).</summary>
internal sealed record RejectedNode(string TypeName) : Node;
