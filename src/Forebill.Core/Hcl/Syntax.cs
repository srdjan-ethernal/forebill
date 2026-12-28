namespace Forebill.Hcl;

/// <summary>A character range in one source file. Fixes edit exactly this range.</summary>
public readonly record struct Span(string File, int Start, int End, int Line);

public abstract class Expr { public int Start; public int End; }
public sealed class Literal(object? value) : Expr { public object? Value { get; } = value; }
public sealed class Template(List<Expr> parts) : Expr { public List<Expr> Parts { get; } = parts; }
public sealed class Traversal(string root, List<Step> steps) : Expr { public string Root { get; } = root; public List<Step> Steps { get; } = steps; }
public sealed class Access(Expr target, List<Step> steps) : Expr { public Expr Target { get; } = target; public List<Step> Steps { get; } = steps; }
public sealed class Call(string name, List<Expr> args, bool expand) : Expr { public string Name { get; } = name; public List<Expr> Args { get; } = args; public bool Expand { get; } = expand; }
public sealed class ListExpr(List<Expr> items) : Expr { public List<Expr> Items { get; } = items; }
public sealed class ObjectExpr(List<(Expr Key, Expr Value)> items) : Expr { public List<(Expr Key, Expr Value)> Items { get; } = items; }
public sealed class ForExpr(string? keyVar, string valueVar, Expr source, Expr? key, Expr value, Expr? condition, bool isObject, bool grouped) : Expr
{
    public string? KeyVar { get; } = keyVar; public string ValueVar { get; } = valueVar; public Expr Source { get; } = source;
    public Expr? Key { get; } = key; public Expr Value { get; } = value; public Expr? Condition { get; } = condition;
    public bool IsObject { get; } = isObject; public bool Grouped { get; } = grouped;
}
public sealed class Conditional(Expr test, Expr yes, Expr no) : Expr { public Expr Test { get; } = test; public Expr Yes { get; } = yes; public Expr No { get; } = no; }
public sealed class Binary(string op, Expr left, Expr right) : Expr { public string Op { get; } = op; public Expr Left { get; } = left; public Expr Right { get; } = right; }
public sealed class Unary(char op, Expr operand) : Expr { public char Op { get; } = op; public Expr Operand { get; } = operand; }

/// <summary>One step of a traversal: a name, an index, or a splat. The old ".*" splat covers only the names that follow it.</summary>
public readonly record struct Step(string? Name, Expr? Index, bool Splat, bool NamesOnly = false);

public sealed record Attr(string Name, Expr Value, Span Span);

public sealed class Body
{
    public Dictionary<string, Attr> Attributes { get; } = new(StringComparer.Ordinal);
    public List<Block> Blocks { get; } = [];
}

public sealed record Block(string Type, List<string> Labels, Body Body, Span Span, int BodyStart);

public sealed class HclException(string message, string file, int line) : Exception($"{file}:{line}: {message}")
{
    public string File { get; } = file;
    public int Line { get; } = line;
}

/// <summary>A value that is not known before apply. Ref names the resource it comes from, when there is one.</summary>
public sealed class Unknown(string reason, string? reference = null)
{
    public string Reason { get; } = reason;
    public string? Ref { get; } = reference;
    public override string ToString() => $"(unknown: {Reason})";
}
