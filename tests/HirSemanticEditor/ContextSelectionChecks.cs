using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using Msync.Compiler;
using Msync.Compiler.Syntax;

internal static class ContextSelectionChecks
{
    private sealed record Entry(object Value, SourceSpan Owner, bool IncludesEnd, int Point, bool Concrete);

    internal static void Run(Action<bool, string> require)
    {
        string[] sources =
        [
            "let value = 7; value;",
            "fn identity(value) { value }; let number = identity(7); let text = identity(\"Klee\"); text;",
            "object Named { item: 7 }; let record = object { text: \"Klee\" }; record::text; Named::item;",
            "fn unfinished(argument) { let local = object { item: 7 }; local::",
            "let kept = 7; let broken: Missing = true; kept;",
            "# astral 😀\r\nlet name = \"a😀\r\nb\";\rlet number = 42;\r\nname;",
            "let ready = $std::bool::both(true, false); ready;",
            string.Concat(Enumerable.Range(0, 400).Select(index => $"let item_{index} = {index};\n"))
        ];
        foreach (string source in sources)
        {
            object? index = Index(EditorCompiler.Analyze(source, "context-selection.msync"));
            if (index is not null) Check(index, source.Length, require);
        }

        object synthetic = Index(EditorCompiler.Analyze("let value = 7; value;", "context-ties.msync"))!;
        object view = View(synthetic);
        object template = Contexts(view).First();
        object[] entries =
        [
            Copy(template, new(0, 12), false, 1, true),
            Copy(template, new(0, 12), false, 5, false),
            Copy(template, new(0, 12), false, 5, true),
            Copy(template, new(0, 12), false, 5, true),
            Copy(template, new(2, 8), true, 3, false),
            Copy(template, new(2, 8), true, 3, false),
            Copy(template, new(3, 5), false, 4, true),
            Copy(template, new(3, 5), false, 6, false),
            Copy(template, new(8, 0), true, 8, false)
        ];
        SetContexts(view, entries);
        Check(synthetic, 15, require);
        SetContexts(view, []);
        Check(synthetic, 15, require);
    }

    private static object? Index(EditorAnalysis analysis) => typeof(EditorAnalysis)
        .GetProperty("SemanticContexts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(analysis);

    private static object View(object index) => index.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
        .Single(field => field.FieldType.Name == "SemanticObservationView").GetValue(index)!;

    private static object[] Contexts(object view) => ((IEnumerable)view.GetType().GetProperty("Contexts")!.GetValue(view)!).Cast<object>().ToArray();

    private static object Copy(object template, SourceSpan owner, bool includesEnd, int point, bool concrete)
    {
        Type type = template.GetType();
        object result = type.GetMethod("<Clone>$")!.Invoke(template, null)!;
        type.GetProperty("Owner")!.SetValue(result, owner);
        type.GetProperty("IncludesEnd")!.SetValue(result, includesEnd);
        type.GetProperty("Point")!.SetValue(result, point);
        type.GetProperty("Concrete")!.SetValue(result, concrete);
        return result;
    }

    private static void SetContexts(object view, object[] entries)
    {
        PropertyInfo property = view.GetType().GetProperty("Contexts")!;
        Type entryType = property.PropertyType.GetGenericArguments()[0];
        Array typed = Array.CreateInstance(entryType, entries.Length);
        Array.Copy(entries, typed, entries.Length);
        MethodInfo create = typeof(ImmutableArray).GetMethods().Single(method => method.Name == "CreateRange"
            && method.GetGenericArguments().Length == 1 && method.GetParameters().Length == 1);
        property.SetValue(view, create.MakeGenericMethod(entryType).Invoke(null, [typed]));
    }

    private static void Check(object index, int length, Action<bool, string> require)
    {
        Entry[] entries = Contexts(View(index)).Select(value =>
        {
            Type type = value.GetType();
            return new Entry(value, (SourceSpan)type.GetProperty("Owner")!.GetValue(value)!,
                (bool)type.GetProperty("IncludesEnd")!.GetValue(value)!, (int)type.GetProperty("Point")!.GetValue(value)!,
                (bool)type.GetProperty("Concrete")!.GetValue(value)!);
        }).ToArray();
        MethodInfo select = index.GetType().GetMethod("ContextsAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (int offset = -1; offset <= length + 1; ++offset)
        {
            Entry[] containing = entries.Where(item => item.Owner.Start <= offset
                && (offset < item.Owner.End || item.IncludesEnd && offset == item.Owner.End) && item.Point <= offset).ToArray();
            Entry[] expected = [];
            if (containing.Length != 0)
            {
                int width = containing.Min(item => item.Owner.Length);
                int point = containing.Where(item => item.Owner.Length == width).Max(item => item.Point);
                expected = containing.Where(item => item.Owner.Length == width && item.Point == point).ToArray();
                if (expected.Any(item => item.Concrete)) expected = expected.Where(item => item.Concrete).ToArray();
            }
            object[] actual = ((IEnumerable)select.Invoke(index, [offset])!).Cast<object>().ToArray();
            require(actual.Length == expected.Length && actual.Zip(expected).All(pair => ReferenceEquals(pair.First, pair.Second.Value)),
                $"Context selection preserves ordered owner/point/concrete ties at UTF-16 offset {offset}");
        }
    }
}
