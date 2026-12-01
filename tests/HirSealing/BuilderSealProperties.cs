using System.Collections.Immutable;
using Msync.Core;
using Msync.Hir;

internal static class BuilderSealProperties
{
    internal static int Run(Func<HirBuilder, HirFunctionId, bool, HirModule> direct,
        params HirModule[] fixtures)
    {
        int checks = 0;
        foreach (bool session in new[] { false, true })
        {
            foreach (bool abandoned in new[] { false, true })
            {
                var builder = Fixture(abandoned);
                var snapshot = direct(builder, new(0), session);
                var expected = HirSealer.Seal(builder.Freeze(new(0), session));
                byte[] originalBytes = Encode(snapshot);
                Check(originalBytes.AsSpan().SequenceEqual(Encode(expected)),
                    "Direct snapshot matches Freeze+Seal artifacts and deterministic remapping.");
                Check(snapshot.Scopes.Single().Site is not null,
                    "Direct snapshot performs Freeze's allocation-site preparation.");
                Check(snapshot.Templates.Length == 1 && snapshot.Functions.Length == 2,
                    "Every template and closed function remains a semantic root.");
                Check(snapshot.Functions[1].Captures[0].SourceValue == snapshot.Templates[0].Captures[0].SourceValue,
                    "Shared capture identity survives remapping.");
                Check(ReferenceEquals(HirSealer.Seal(snapshot), snapshot),
                    "Direct snapshot is canonical and preserves public seal fast-path identity.");
                using (builder.BeginTransaction())
                {
                    builder.SetFunction(new(0), builder.Functions[0] with { Name = "pending" });
                    builder.SetLocation(new(0), builder.Locations[0] with { Name = "pending" });
                    builder.SetExports([new("pending", new(0))]);
                    builder.SetUnresolvedImports([]);
                    builder.Sources.Add(new("later-source", "later text"));
                    builder.Literal(new(HirLiteralKind.Number, Number: 999), new(0), new(new(0), 0, 1));
                    Check(originalBytes.AsSpan().SequenceEqual(Encode(snapshot)),
                        "Published snapshot cannot observe a later uncommitted transaction.");
                }
                Check(originalBytes.AsSpan().SequenceEqual(Encode(snapshot)),
                    "Rollback cannot mutate a previously published snapshot.");
                builder.Sources[0] = new("replaced-source", "replacement text");
                builder.Nodes[0] = builder.Nodes[0] with { Text = "replaced node" };
                builder.SetFunction(new(0), builder.Functions[0] with { Name = "accepted-later" });
                builder.SetLocation(new(0), builder.Locations[0] with { Name = "accepted-later" });
                builder.SetExports([]);
                builder.SetUnresolvedImports([]);
                Check(originalBytes.AsSpan().SequenceEqual(Encode(snapshot)),
                    "Later accepted writes retain old source ranges, locations, exports and node contents.");
            }
        }
        foreach (var fixture in fixtures)
        {
            var builder = CopyToBuilder(fixture);
            var actual = direct(builder, fixture.Entry, fixture.IsSession);
            Check(Encode(actual).AsSpan().SequenceEqual(Encode(HirSealer.Seal(fixture))),
                "Existing full-payload fixture matches direct builder compaction exactly.");
        }
        return checks;

        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            ++checks;
        }
    }

    private static HirBuilder CopyToBuilder(HirModule module)
    {
        var builder = new HirBuilder();
        builder.Sources.AddRange(module.Sources);
        builder.Types.AddRange(module.Types);
        builder.Locations.AddRange(module.Locations);
        builder.Functions.AddRange(module.Functions);
        builder.Templates.AddRange(module.Templates);
        builder.Nodes.AddRange(module.Nodes);
        builder.Edges.AddRange(module.Edges);
        builder.Literals.AddRange(module.Literals);
        builder.ScopeLayouts.AddRange(module.ScopeLayouts);
        builder.Signatures.AddRange(module.Signatures);
        builder.Calls.AddRange(module.Calls);
        builder.Closures.AddRange(module.Closures);
        builder.Scopes.AddRange(module.Scopes);
        builder.Fors.AddRange(module.Fors);
        builder.Matches.AddRange(module.Matches);
        builder.Barriers.AddRange(module.Barriers);
        builder.Adaptations.AddRange(module.Adaptations);
        if (!module.TemplateClosures.IsDefault) builder.TemplateClosures.AddRange(module.TemplateClosures);
        if (!module.Concepts.IsDefault) builder.Concepts.AddRange(module.Concepts);
        builder.SetExports(module.Exports);
        builder.SetUnresolvedImports(module.UnresolvedImports);
        return builder;
    }

    private static HirBuilder Fixture(bool abandoned)
    {
        var builder = new HirBuilder();
        builder.Sources.Add(new("old-source", "original text"));
        var source = new HirSourceRange(new(0), 0, 1);
        var number = builder.Type(TypeRef.Number);
        var scope = builder.Type(TypeRef.Scope);
        builder.Locations.Add(new("alias", number, source, new(0)));
        builder.SetExports([new("alias", new(0))]);
        builder.SetUnresolvedImports([new(0)]);
        if (abandoned)
        {
            var unused = builder.Literal(new(HirLiteralKind.Number, Number: -1), number, source);
            builder.Edges.Add(unused);
        }
        var captured = builder.Literal(new(HirLiteralKind.Number, Number: 7), number, source);
        ImmutableArray<HirCapture> captures = [new(new(0), HirCaptureMode.Value, new(-1), captured)];
        builder.ScopeLayouts.Add(new([]));
        builder.Scopes.Add(new(0, []));
        var construction = builder.Add(HirKind.Scope, scope, source, data: 0);
        var body = builder.Add(HirKind.Block, number, source, [construction, captured]);
        builder.Functions.Add(new("main", [], [], number, body));
        builder.Functions.Add(new("unused-closed", [], captures, number, captured));
        builder.Templates.Add(new("unused-template", [], [], captured, source, captures));
        return builder;
    }

    private static byte[] Encode(HirModule module)
    {
        using var stream = new MemoryStream();
        HirArtifact.Write(module, stream);
        return stream.ToArray();
    }
}
