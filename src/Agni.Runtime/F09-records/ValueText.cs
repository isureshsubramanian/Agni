using System.Reflection;
using System.Runtime.CompilerServices;
using ParameterExpression = System.Linq.Expressions.ParameterExpression;
using System.Text;

namespace Agni.Runtime;

public static class ValueText
{
    public const string ForeignErrorText = "a .NET method failed in ";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly ConditionalWeakTable<Type, Shape> s_shapes = [];

    public static string Of(object value, SourceLocation location) => Write(value, quoteText: false, location);

    public static string Write(object? value, bool quoteText) => Write(value, quoteText, null);

    internal static string WriteInterface(object? value, bool quoteText, string aliases) =>
        Write(value, quoteText, null, aliases);

    internal static Shape ShapeOf(Type type) => s_shapes.GetValue(type, static made => Shape.Of(made));

    [ThreadStatic]
    private static Buffers? t_buffers;

    private static string Write(object? value, bool quoteText, SourceLocation? location, string? aliases = null)
    {
        Buffers buffers = t_buffers ?? new Buffers();
        t_buffers = null;
        try
        {
            return Write(value, quoteText, location, buffers, aliases);
        }
        finally
        {
            buffers.Clear();
            t_buffers = buffers;
        }
    }

    private sealed class Buffers
    {
        public StringBuilder Text { get; } = new();

        public Stack<Piece> Pending { get; } = new();

        public List<Piece> Parts { get; } = [];

        public HashSet<object> Open { get; } = new(ReferenceEqualityComparer.Instance);

        public void Clear()
        {
            Text.Clear();
            Pending.Clear();
            Parts.Clear();
            Open.Clear();
            if (Text.Capacity > 1 << 16)
            {
                Text.Capacity = 1 << 16;
            }
        }
    }

    private static string Write(object? value, bool quoteText, SourceLocation? location, Buffers buffers, string? aliases)
    {
        StringBuilder text = buffers.Text;
        Stack<Piece> pending = buffers.Pending;
        List<Piece> parts = buffers.Parts;
        HashSet<object> open = buffers.Open;
        pending.Push(new Piece(value, quoteText, PieceKind.Value));
        while (pending.TryPop(out Piece piece))
        {
            switch (piece.Kind)
            {
                case PieceKind.Literal:
                    text.Append((string)piece.Value!);
                    continue;
                case PieceKind.Close:
                    open.Remove(piece.Value!);
                    continue;
                default:
                    break;
            }

            switch (piece.Value)
            {
                case long whole:
                    text.Append(AgniText.OfInt(whole));
                    break;
                case double number:
                    text.Append(AgniText.OfFloat(number));
                    break;
                case byte small:
                    text.Append(AgniText.OfByte(small));
                    break;
                case bool truth:
                    text.Append(AgniText.OfBool(truth));
                    break;
                case string words:
                    text.Append(piece.Quote ? DataText.Quote(words) : words);
                    break;
                case IAgniData or TextBoundary.ICollection:
                    if (!open.Add(piece.Value))
                    {
                        if (aliases is not null)
                        {
                            text.Append(InterfaceText.HiddenName(piece.Value, aliases));
                            break;
                        }

                        if (location is { } at)
                        {
                            ProgramStop.Stop(StopKind.ValueContainsItself, at, string.Empty);
                        }

                        throw new InvalidOperationException("This value contains itself, so it cannot be turned into text.");
                    }

                    parts.Clear();
                    if (piece.Value is IAgniData data)
                    {
                        DataParts(data, parts);
                    }
                    else
                    {
                        CollectionParts((TextBoundary.ICollection)piece.Value, parts);
                    }

                    pending.Push(new Piece(piece.Value, Quote: false, PieceKind.Close));
                    for (int i = parts.Count - 1; i >= 0; i--)
                    {
                        pending.Push(parts[i]);
                    }

                    break;
                default:
                    if (aliases is not null)
                    {
                        text.Append(InterfaceText.HiddenName(piece.Value, aliases));
                        break;
                    }

                    if (location is { } where)
                    {
                        ProgramStop.Stop(StopKind.NotText, where, string.Empty);
                    }

                    throw new InvalidOperationException("This value cannot be turned into text.");
            }
        }

        return text.ToString();
    }

    private static void DataParts(IAgniData data, List<Piece> parts)
    {
        Shape shape = ShapeOf(data.GetType());
        if (shape.IsForeignError)
        {
            parts.Add(Literal(ForeignErrorText + (string?)shape.Fields[0](data) + " (" + (string?)shape.Fields[1](data) + ")"));
            return;
        }

        if (shape.IsDatabaseError)
        {
            parts.Add(Literal((string?)shape.Fields[1](data) ?? string.Empty));
            return;
        }

        if (shape.IsSettingsError && shape.Fields[0](data) is AgniList<string> lines)
        {
            parts.Add(Literal(string.Join('\n', Enumerable.Range(0, (int)lines.Length).Select(lines.ItemAt))));
            return;
        }

        if (shape.IsRuntime)
        {
            string name = shape.Name switch
            {
                "AgniNone" => "None",
                "AgniSome" => "Some",
                "AgniOk" => "Ok",
                "AgniErr" => "Err",
                _ => shape.Name,
            };
            if (shape.Name == "AgniNone")
            {
                parts.Add(Literal(name));
                return;
            }

            parts.Add(Literal(name + "("));
            for (int i = 0; i < shape.Fields.Count; i++)
            {
                if (i > 0)
                {
                    parts.Add(Literal(", "));
                }

                parts.Add(Item(shape.Fields[i](data)));
            }

            parts.Add(Literal(")"));
            return;
        }

        if (shape.Fields.Count == 0)
        {
            parts.Add(Literal(shape.Name));
            return;
        }

        for (int i = 0; i < shape.Fields.Count; i++)
        {
            parts.Add(Literal(shape.Labels[i]));
            parts.Add(shape.Personal[i] ? Literal(PersonalFields.Text) : Item(shape.Fields[i](data)));
        }

        parts.Add(Literal(")"));
    }

    private static void CollectionParts(TextBoundary.ICollection collection, List<Piece> parts)
    {
        object?[] items = collection.BoundaryItems();
        Type definition = collection.GetType().GetGenericTypeDefinition();
        if (definition == typeof(AgniMap<,>))
        {
            if (items.Length == 0)
            {
                parts.Add(Literal("[:]"));
                return;
            }

            parts.Add(Literal("["));
            for (int i = 0; i < items.Length; i += 2)
            {
                if (i > 0)
                {
                    parts.Add(Literal(", "));
                }

                parts.Add(Item(items[i]));
                parts.Add(Literal(": "));
                parts.Add(Item(items[i + 1]));
            }

            parts.Add(Literal("]"));
            return;
        }

        bool isSet = definition == typeof(AgniSet<>);
        parts.Add(Literal(isSet ? "Set([" : "["));
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0)
            {
                parts.Add(Literal(", "));
            }

            parts.Add(Item(items[i]));
        }

        parts.Add(Literal(isSet ? "])" : "]"));
    }

    private static Piece Literal(string text) => new(text, Quote: false, PieceKind.Literal);

    private static Piece Item(object? value) => new(value, Quote: true, PieceKind.Value);

    private enum PieceKind
    {
        Value,
        Literal,
        Close,
    }

    private readonly record struct Piece(object? Value, bool Quote, PieceKind Kind);

    internal sealed record Shape(string Name, bool IsRuntime, IReadOnlyList<string> Names, IReadOnlyList<Func<object, object?>> Fields, ConstructorInfo? Constructor)
    {
        public bool HoldsReferences { get; init; } = true;

        public bool IsForeignError { get; init; }

        public bool IsDatabaseError { get; init; }

        public bool IsSettingsError { get; init; }

        public bool Writable { get; init; }

        public IReadOnlyList<bool> Personal { get; init; } = [];

        private Func<object?[], object>? _make;

        public object Make(object?[] parts) => (_make ??= Maker(Constructor!))(parts);

        public object?[] Read(object value)
        {
            var parts = new object?[Fields.Count];
            for (int i = 0; i < parts.Length; i++)
            {
                parts[i] = Fields[i](value);
            }

            return parts;
        }

        private static Func<object?[], object> Maker(ConstructorInfo constructor)
        {
            ParameterExpression parts = System.Linq.Expressions.Expression.Parameter(typeof(object?[]), "parts");
            System.Linq.Expressions.Expression[] arguments = [.. constructor.GetParameters().Select((p, i) => System.Linq.Expressions.Expression.Convert(
                System.Linq.Expressions.Expression.ArrayIndex(parts, System.Linq.Expressions.Expression.Constant(i)), p.ParameterType))];
            return System.Linq.Expressions.Expression.Lambda<Func<object?[], object>>(
                System.Linq.Expressions.Expression.Convert(System.Linq.Expressions.Expression.New(constructor, arguments), typeof(object)), parts).Compile();
        }

        public IReadOnlyList<string> Labels { get; } = [.. Names.Select((field, i) => (i == 0 ? Name + "(" : ", ") + field + ": ")];

        public static Shape Of(Type type)
        {
            string name = type.Name.Split('`')[0];
            ConstructorInfo[] constructors = type.GetConstructors();
            if (constructors.Length == 0)
            {
                constructors = type.GetConstructors(Members);
            }

            if (constructors.Length != 1)
            {
                throw new InvalidOperationException("The Agni value type " + type.Name + " has " + constructors.Length + " constructors; its fields cannot be read.");
            }

            ParameterInfo[] parameters = constructors[0].GetParameters();
            string[] names = [.. parameters.Select(static p => p.Name!)];
            Func<object, object?>[] fields = [.. names.Select(field => Reader(type, field))];
            bool isRuntime = type.Namespace == "Agni.Runtime" && type != typeof(JsonError) && type != typeof(JsonProblem);
            return new Shape(name, isRuntime, names, fields, constructors[0])
            {
                HoldsReferences = parameters.Any(static p => !p.ParameterType.IsValueType),
                Writable = type.GetFields(BindingFlags.Instance | BindingFlags.Public).Any(static f => !f.IsInitOnly)
                    || type.GetProperties(BindingFlags.Instance | BindingFlags.Public).Any(static p => p.SetMethod is { IsPublic: true }),
                IsForeignError = !isRuntime && name == "ForeignError" && names is ["method", "kind"],
                IsDatabaseError = !isRuntime && name == "DbError" && names is ["kind", "message"],
                IsSettingsError = typeof(ISettingsError).IsAssignableFrom(type),
                Personal = [.. names.Select(field => !isRuntime && PersonalFields.IsPersonal(type, name, field))],
            };
        }

        private static Func<object, object?> Reader(Type type, string name)
        {
            MemberInfo member = (MemberInfo?)type.GetField(name, Members)
                ?? type.GetProperty(name, Members | BindingFlags.IgnoreCase)
                ?? throw new InvalidOperationException("The value of type " + type.Name + " has no field " + name + ".");
            ParameterExpression value = System.Linq.Expressions.Expression.Parameter(typeof(object), "value");
            System.Linq.Expressions.Expression read = System.Linq.Expressions.Expression.MakeMemberAccess(
                System.Linq.Expressions.Expression.Convert(value, type), member);
            return System.Linq.Expressions.Expression.Lambda<Func<object, object?>>(
                System.Linq.Expressions.Expression.Convert(read, typeof(object)), value).Compile();
        }
    }
}
