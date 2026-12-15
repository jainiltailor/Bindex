using System.Globalization;
using System.Text;

namespace Bindex.Core.Expressions;

/// <summary>Raised when an expression cannot be parsed or evaluated. <see cref="Position"/> is 0-based.</summary>
public sealed class ExpressionException : Exception
{
    public ExpressionException()
    {
    }

    public ExpressionException(string message)
        : base(message)
    {
    }

    public ExpressionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ExpressionException(string message, int position)
        : base($"{message} (at position {position + 1})")
    {
        Position = position;
    }

    public int Position { get; }
}

/// <summary>
/// A compiled mapping expression. The language is deliberately small and sandboxed: column references,
/// string/number/boolean literals, a fixed list of pure functions, comparison, logic, string
/// concatenation with +, and the ternary operator. There is no way to reach .NET types, I/O or the network.
/// </summary>
/// <example>
/// <c>norm_mac(MacAddr)</c>, <c>IsActive ? 'active' : 'retired'</c>, <c>concat(ModelName, '@', ModelVer)</c>
/// </example>
public sealed class Expression
{
    public const int MaxLength = 2000;
    public const int MaxDepth = 32;

    private readonly Node _root;

    private Expression(string text, Node root, IReadOnlySet<string> columns)
    {
        Text = text;
        _root = root;
        Columns = columns;
    }

    public string Text { get; }

    /// <summary>Every column the expression reads.</summary>
    public IReadOnlySet<string> Columns { get; }

    public static Expression Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxLength)
        {
            throw new ExpressionException($"Expression is longer than {MaxLength} characters.", 0);
        }

        var parser = new Parser(text);
        var root = parser.ParseAll();
        return new Expression(text, root, parser.Columns);
    }

    /// <summary>Evaluates against one row. Missing columns read as null; column names match case-insensitively.</summary>
    public object? Evaluate(IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _root.Evaluate(new RowScope(row));
    }

    /// <summary>Evaluates and converts the result to text (null stays null).</summary>
    public string? EvaluateText(IReadOnlyDictionary<string, object?> row) => Values.ToText(Evaluate(row));

    public override string ToString() => Text;

    internal sealed class RowScope(IReadOnlyDictionary<string, object?> row)
    {
        private Dictionary<string, object?>? _insensitive;

        public object? Get(string column)
        {
            if (row.TryGetValue(column, out var value))
            {
                return value;
            }

            _insensitive ??= row.GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
            return _insensitive.GetValueOrDefault(column);
        }
    }

    internal abstract class Node
    {
        public abstract object? Evaluate(RowScope scope);
    }

    private sealed class Literal(object? value) : Node
    {
        public override object? Evaluate(RowScope scope) => value;
    }

    private sealed class Column(string name) : Node
    {
        public override object? Evaluate(RowScope scope) => scope.Get(name);
    }

    private sealed class Call(string name, Func<object?[], object?> function, Node[] args) : Node
    {
        public string Name { get; } = name;

        public override object? Evaluate(RowScope scope) => function(args.Select(a => a.Evaluate(scope)).ToArray());
    }

    private sealed class Unary(string op, Node operand) : Node
    {
        public override object? Evaluate(RowScope scope) => op switch
        {
            "!" => !Values.Truthy(operand.Evaluate(scope)),
            "-" => -Values.ToNumber(operand.Evaluate(scope)),
            _ => throw new ExpressionException($"Unknown operator {op}."),
        };
    }

    private sealed class Binary(string op, Node left, Node right) : Node
    {
        public override object? Evaluate(RowScope scope)
        {
            switch (op)
            {
                case "&&":
                    return Values.Truthy(left.Evaluate(scope)) && Values.Truthy(right.Evaluate(scope));
                case "||":
                    return Values.Truthy(left.Evaluate(scope)) || Values.Truthy(right.Evaluate(scope));
                case "??":
                    return left.Evaluate(scope) ?? right.Evaluate(scope);
            }

            var l = left.Evaluate(scope);
            var r = right.Evaluate(scope);
            return op switch
            {
                "==" => Values.AreEqual(l, r),
                "!=" => !Values.AreEqual(l, r),
                "<" => Values.Compare(l, r) < 0,
                "<=" => Values.Compare(l, r) <= 0,
                ">" => Values.Compare(l, r) > 0,
                ">=" => Values.Compare(l, r) >= 0,
                "+" => l is null || r is null ? null : Values.ToText(l) + Values.ToText(r),
                _ => throw new ExpressionException($"Unknown operator {op}."),
            };
        }
    }

    private sealed class Conditional(Node condition, Node whenTrue, Node whenFalse) : Node
    {
        public override object? Evaluate(RowScope scope) =>
            Values.Truthy(condition.Evaluate(scope)) ? whenTrue.Evaluate(scope) : whenFalse.Evaluate(scope);
    }

    /// <summary>Recursive-descent parser. Precedence: ?: , ??, ||, &&, equality, comparison, +, unary.</summary>
    private sealed class Parser(string text)
    {
        private int _pos;
        private int _depth;

        public HashSet<string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Node ParseAll()
        {
            SkipSpace();
            if (_pos >= text.Length)
            {
                throw new ExpressionException("Expression is empty.", 0);
            }

            var node = ParseConditional();
            SkipSpace();
            if (_pos < text.Length)
            {
                throw new ExpressionException($"Unexpected '{text[_pos]}'.", _pos);
            }

            return node;
        }

        private Node ParseConditional()
        {
            Enter();
            var condition = ParseCoalesce();
            if (TryConsume("?"))
            {
                var whenTrue = ParseConditional();
                Expect(":");
                var whenFalse = ParseConditional();
                condition = new Conditional(condition, whenTrue, whenFalse);
            }

            _depth--;
            return condition;
        }

        private Node ParseCoalesce() => ParseLeft(ParseOr, "??");

        private Node ParseOr() => ParseLeft(ParseAnd, "||");

        private Node ParseAnd() => ParseLeft(ParseEquality, "&&");

        private Node ParseEquality() => ParseLeft(ParseComparison, "==", "!=");

        private Node ParseComparison() => ParseLeft(ParseAdditive, "<=", ">=", "<", ">");

        private Node ParseAdditive() => ParseLeft(ParseUnary, "+");

        private Node ParseLeft(Func<Node> next, params string[] operators)
        {
            var left = next();
            while (true)
            {
                var op = operators.FirstOrDefault(o => Peek(o) && !(o == "?" && Peek("??")));
                if (op is null)
                {
                    return left;
                }

                _pos += op.Length;
                left = new Binary(op, left, next());
            }
        }

        private Node ParseUnary()
        {
            if (TryConsume("!") )
            {
                return new Unary("!", ParseUnary());
            }

            if (Peek("-") && _pos + 1 < text.Length && char.IsAsciiDigit(text[_pos + 1]))
            {
                return ParsePrimary();
            }

            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            SkipSpace();
            if (_pos >= text.Length)
            {
                throw new ExpressionException("Unexpected end of expression.", _pos);
            }

            var c = text[_pos];
            if (c == '(')
            {
                _pos++;
                Enter();
                var inner = ParseConditional();
                _depth--;
                Expect(")");
                return inner;
            }

            if (c is '\'' or '"')
            {
                return new Literal(ReadString(c));
            }

            if (char.IsAsciiDigit(c) || (c == '-' && _pos + 1 < text.Length && char.IsAsciiDigit(text[_pos + 1])))
            {
                return new Literal(ReadNumber());
            }

            if (char.IsAsciiLetter(c) || c == '_' || c == '[')
            {
                var start = _pos;
                var name = ReadIdentifier();
                if (name is "true" or "false")
                {
                    return new Literal(name == "true");
                }

                if (name == "null")
                {
                    return new Literal(null);
                }

                SkipSpace();
                if (_pos < text.Length && text[_pos] == '(')
                {
                    _pos++;
                    var args = new List<Node>();
                    SkipSpace();
                    if (!TryConsume(")"))
                    {
                        do
                        {
                            args.Add(ParseConditional());
                        }
                        while (TryConsume(","));

                        Expect(")");
                    }

                    var function = Functions.Resolve(name, args.Count, start);
                    return new Call(name, function, [.. args]);
                }

                Columns.Add(name);
                return new Column(name);
            }

            throw new ExpressionException($"Unexpected '{c}'.", _pos);
        }

        private string ReadString(char quote)
        {
            var start = _pos;
            _pos++;
            var sb = new StringBuilder();
            while (_pos < text.Length)
            {
                var c = text[_pos++];
                if (c == quote)
                {
                    if (_pos < text.Length && text[_pos] == quote)
                    {
                        sb.Append(quote); // doubled quote
                        _pos++;
                        continue;
                    }

                    return sb.ToString();
                }

                sb.Append(c);
            }

            throw new ExpressionException("Unterminated string literal.", start);
        }

        private double ReadNumber()
        {
            var start = _pos;
            if (text[_pos] == '-')
            {
                _pos++;
            }

            while (_pos < text.Length && (char.IsAsciiDigit(text[_pos]) || text[_pos] == '.'))
            {
                _pos++;
            }

            if (!double.TryParse(text.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw new ExpressionException("Invalid number.", start);
            }

            return value;
        }

        private string ReadIdentifier()
        {
            // [Bracketed Name] allows columns with spaces or symbols.
            if (text[_pos] == '[')
            {
                var start = _pos++;
                var end = text.IndexOf(']', _pos);
                if (end < 0)
                {
                    throw new ExpressionException("Unterminated [column name].", start);
                }

                var name = text[_pos..end];
                _pos = end + 1;
                return name;
            }

            var begin = _pos;
            while (_pos < text.Length && (char.IsAsciiLetterOrDigit(text[_pos]) || text[_pos] == '_'))
            {
                _pos++;
            }

            return text[begin.._pos];
        }

        private void Enter()
        {
            if (++_depth > MaxDepth)
            {
                throw new ExpressionException($"Expression is nested more than {MaxDepth} levels deep.", _pos);
            }
        }

        private bool Peek(string token)
        {
            SkipSpace();
            return string.CompareOrdinal(text, _pos, token, 0, token.Length) == 0;
        }

        private bool TryConsume(string token)
        {
            if (!Peek(token))
            {
                return false;
            }

            // Do not let "!" swallow the first character of "!=".
            if (token == "!" && _pos + 1 < text.Length && text[_pos + 1] == '=')
            {
                return false;
            }

            _pos += token.Length;
            return true;
        }

        private void Expect(string token)
        {
            if (!TryConsume(token))
            {
                throw new ExpressionException($"Expected '{token}'.", _pos);
            }
        }

        private void SkipSpace()
        {
            while (_pos < text.Length && char.IsWhiteSpace(text[_pos]))
            {
                _pos++;
            }
        }
    }
}
