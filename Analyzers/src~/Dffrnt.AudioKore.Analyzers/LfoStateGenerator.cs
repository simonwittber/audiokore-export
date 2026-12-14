using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Dffrnt.AudioKore.Analyzers
{
    // Generates the LFO machinery every [Modulated] Sweep route would otherwise hand-write,
    // for the nodes that opt in with [GenerateLfos] (see Runtime/Dsp/LfoGeneration.cs):
    //
    //   internal struct Lfos        one phase + random-walk slot per Sweep route in Params
    //   public struct LfoLive       per route: the applied live value and the raw LFO (-1..1)
    //   StepLfos(...)               advances every route by the LfoTime, evaluates its waveform,
    //                               applies the field's [Modulated] maths, writes the telemetry
    //   Apply<Name>(base, p, lfo)   the route's maths around a caller-supplied base, for the
    //                               routes that sweep around a derived base (a note-tracked cutoff)
    //   ResetLfos()                 zeroes the state (a note-on's fresh phases, say)
    //
    // The caller's own xorshift stream is handed in by ref: per LfoMath's rule the node owns
    // its randomness (the walks share the pluck noise's stream), so the generated code only
    // owns the phases and walk states. The maths is read from each field's [Modulated]
    // attribute (kind + clamp range), so the DSP and the UI's swing bands cannot drift.
    //
    // The walk recurses into nested param structs (a Points chain, say) but stops at another
    // node's Params (that node generates its own) and skips arrays and fixed buffers (the
    // banked sites own those by hand). A Sweep without [Modulated] is reported and skipped —
    // the generator cannot know its maths.
    //
    // Type checks follow ParamsLerpGenerator's spellings (the CLR/C# name split across Roslyn
    // hosts), and the parts-emission mirrors its nested-struct handling.
    [Generator(LanguageNames.CSharp)]
    public class LfoStateGenerator : ISourceGenerator
    {
        const string DspNamespace = "Dffrnt.AudioKore.Dsp";

        static readonly DiagnosticDescriptor SweepWithoutModulated = new(
            "AK0008",
            "Sweep field without [Modulated]",
            "Field '{0}' of '{1}' is a Sweep without [Modulated]; the generated LFO machinery cannot know its maths and skips the route.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public void Initialize(GeneratorInitializationContext context)
        {
        }

        public void Execute(GeneratorExecutionContext context)
        {
            // The nodes, deduplicated: a partial struct declares one StructDeclarationSyntax per
            // part (SpaceEngine alone spans several files), and every part resolves to the same
            // symbol — emitting per declaration would add the same hint name twice, which aborts
            // the whole run. Collected first, emitted in a second pass.
            var nodes = new List<(INamedTypeSymbol symbol, List<Route> routes)>();
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var tree in context.Compilation.SyntaxTrees)
            {
                if (!tree.FilePath.EndsWith(".cs")) continue;
                var root = tree.GetRoot(context.CancellationToken);
                var model = context.Compilation.GetSemanticModel(tree);
                foreach (var declaration in root.DescendantNodes().OfType<StructDeclarationSyntax>())
                {
                    var symbol = model.GetDeclaredSymbol(declaration) as INamedTypeSymbol;
                    if (symbol == null || !seen.Add(symbol)) continue;
                    if (!Implements(symbol, "IDspNode", DspNamespace)) continue;
                    if (!symbol.GetAttributes().Any(a => a.AttributeClass?.Name == "GenerateLfosAttribute")) continue;
                    var parameters = Nested(symbol, "Params");
                    if (parameters == null) continue;

                    var routes = new List<Route>();
                    Walk(context, symbol, parameters, "", routes);
                    if (routes.Count == 0) continue;
                    nodes.Add((symbol, routes));
                }
            }
            foreach (var (symbol, routes) in nodes)
                context.AddSource($"Lfo.{symbol.Name}.g.cs", Src(Emit(symbol, routes)));
        }

        static SourceText Src(string text) => SourceText.From(text, Encoding.UTF8);

        // ------------------------------------------------------------------ model

        class Route
        {
            public string Name;      // the field's name (cutoff)
            public string Path;      // the params path (cutoff, points.p0.cutoff)
            public string Slot;      // the generated member's name: the path, underscores joined
            public string[] Segments; // the path's segments, for the telemetry walk
            public int Kind;         // the [Modulated] ModKind
            public float Min;        // the [Modulated] clamp range
            public float Max;
            public bool HasTelemetrySlot;   // the node's Telemetry tree has a same-named float leaf
        }

        // The node's Telemetry struct, or null.
        static INamedTypeSymbol TelemetryOf(INamedTypeSymbol node) => Nested(node, "Telemetry");

        static void Walk(GeneratorExecutionContext context, INamedTypeSymbol node,
            INamedTypeSymbol paramsType, string prefix, List<Route> routes)
        {
            var telemetry = TelemetryOf(node);
            foreach (var field in Fields(paramsType))
            {
                if (IsSweep(field.Type))
                {
                    var route = RouteFrom(context, node, field, prefix, telemetry);
                    if (route != null) routes.Add(route);
                    continue;
                }
                // Recurse into nested param structs, but never into another node's Params
                // (that node generates its own) nor into arrays / fixed buffers (the banked
                // sites own those by hand).
                if (field.Type is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Struct
                    && !IsNodeParams(nested))
                    Walk(context, node, nested, prefix + field.Name + ".", routes);
            }
        }

        static Route RouteFrom(GeneratorExecutionContext context, INamedTypeSymbol node,
            IFieldSymbol field, string prefix, INamedTypeSymbol telemetry)
        {
            var modulated = field.GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.Name == "ModulatedAttribute");
            if (modulated == null || modulated.ConstructorArguments.Length < 3)
            {
                context.ReportDiagnostic(Diagnostic.Create(SweepWithoutModulated, field.Locations[0],
                    field.Name, node.Name));
                return null;
            }
            var path = prefix + field.Name;
            var segments = path.Split('.');
            return new Route
            {
                Name = field.Name,
                Path = path,
                Slot = path.Replace(".", "_"),
                Segments = segments,
                Kind = Convert.ToInt32(modulated.ConstructorArguments[0].Value),
                Min = Convert.ToSingle(modulated.ConstructorArguments[1].Value),
                Max = Convert.ToSingle(modulated.ConstructorArguments[2].Value),
                HasTelemetrySlot = HasTelemetrySlot(telemetry, segments)
            };
        }

        // The telemetry leaf a route writes: the struct fields named like the path's leading
        // segments, ending in a float named like the last one (telemetry.points.p0.cutoff).
        static bool HasTelemetrySlot(INamedTypeSymbol telemetry, string[] segments)
        {
            var current = telemetry;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                if (current == null) return false;
                var field = Fields(current).FirstOrDefault(f => f.Name == segments[i]
                    && f.Type is INamedTypeSymbol n && n.TypeKind == TypeKind.Struct);
                current = (INamedTypeSymbol)((field as IFieldSymbol)?.Type);
            }
            return current != null && Fields(current)
                .Any(f => f.Name == segments[segments.Length - 1] && IsFloat(f.Type));
        }

        // A struct named Params owned by an IDspNode: another node's parameter tree.
        static bool IsNodeParams(INamedTypeSymbol t) =>
            t.Name == "Params" && t.ContainingType != null
            && Implements(t.ContainingType, "IDspNode", DspNamespace);

        static bool IsSweep(ITypeSymbol type) =>
            type is INamedTypeSymbol n && n.TypeKind == TypeKind.Struct
            && n.Name == "Sweep"
            && n.ContainingNamespace != null
            && n.ContainingNamespace.ToDisplayString() == "Dffrnt.AudioKore";

        // ------------------------------------------------------------------ detection

        static bool Implements(ITypeSymbol t, string name, string namespaceName)
        {
            var stack = new Stack<ITypeSymbol>();
            stack.Push(t);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                foreach (var i in current.Interfaces)
                {
                    if (InNamespace(i, name, namespaceName)) return true;
                    stack.Push(i);
                }
            }
            return false;
        }

        static bool InNamespace(ITypeSymbol t, string name, string namespaceName) =>
            t is INamedTypeSymbol n
            && n.Name == name
            && n.ContainingNamespace != null
            && n.ContainingNamespace.ToDisplayString() == namespaceName;

        static INamedTypeSymbol Nested(INamedTypeSymbol t, string name) =>
            t.GetMembers(name).OfType<INamedTypeSymbol>().FirstOrDefault(m => m.TypeKind == TypeKind.Struct);

        static IEnumerable<IFieldSymbol> Fields(ITypeSymbol t) =>
            t.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic);

        // ------------------------------------------------------------------ type checks

        static bool IsFloat(ITypeSymbol type) => type.Name == "float" || type.Name == "Single";

        // ------------------------------------------------------------------ emission

        static string Emit(INamedTypeSymbol node, List<Route> routes)
        {
            var s = new StringBuilder();
            s.AppendLine("// <auto-generated/> Generated by LfoStateGenerator. Do not edit.");
            s.AppendLine("using Dffrnt.AudioKore.Dsp;");
            s.AppendLine("using Unity.Mathematics;");
            s.AppendLine();

            var namespaceName = node.ContainingNamespace?.ToDisplayString() ?? "";
            if (namespaceName.Length > 0)
            {
                s.AppendLine($"namespace {namespaceName}");
                s.AppendLine("{");
            }

            // The containing parts, outermost first (SpaceEngine -> Params).
            var parts = new List<INamedTypeSymbol>();
            for (var t = node.ContainingType; t != null; t = t.ContainingType)
                parts.Insert(0, t);
            var indent = "";
            foreach (var containing in parts)
            {
                var kind = containing.TypeKind == TypeKind.Struct ? "struct" : "class";
                s.AppendLine($"{indent}{StructModifiers(containing)}partial {kind} {containing.Name}");
                s.AppendLine($"{indent}{{");
                indent += "    ";
            }

            s.AppendLine($"{indent}{StructModifiers(node)}partial struct {node.Name}");
            s.AppendLine($"{indent}{{");

            // The state: one phase and random-walk slot per route (the node's xorshift stream
            // stays the caller's).
            s.AppendLine($"{indent}    // Generated: one LFO slot per Sweep route in Params (the caller owns the node's xorshift stream).");
            s.AppendLine($"{indent}    internal struct Lfos");
            s.AppendLine($"{indent}    {{");
            foreach (var route in routes)
            {
                s.AppendLine($"{indent}        public double {route.Slot}Phase; // radians, wrapped to [0, tau)");
                s.AppendLine($"{indent}        public float {route.Slot}Rand;  // the random walk's state (SpaceLfoType.Random)");
            }
            s.AppendLine($"{indent}    }}");
            s.AppendLine();
            s.AppendLine($"{indent}    Lfos lfos;");
            s.AppendLine();

            // The live values: the applied value (the declared base swung and clamped to the
            // field's [Modulated] range) and the raw LFO for the derived-base sites.
            s.AppendLine($"{indent}    // Generated: the routes' live values. <name> the [Modulated] maths applied to the");
            s.AppendLine($"{indent}    // declared value and clamped to its range; <name>Lfo the raw LFO (-1..1) for the");
            s.AppendLine($"{indent}    // sites that sweep around a derived base (they apply it with Apply<Name>).");
            s.AppendLine($"{indent}    public struct LfoLive");
            s.AppendLine($"{indent}    {{");
            foreach (var route in routes)
            {
                s.AppendLine($"{indent}        public float {route.Slot};");
                s.AppendLine($"{indent}        public float {route.Slot}Lfo;");
            }
            s.AppendLine($"{indent}    }}");
            s.AppendLine();

            // StepLfos: the advance, the evaluation, the apply and the telemetry write.
            // The telemetry param exists only when the node carries its own telemetry struct
            // field (a child node): a root's telemetry is a NativeReference assigned wholesale
            // at block end, so its StepLfos only returns the live values for the caller to
            // publish.
            var telemetryStruct = TelemetryOf(node);
            var withTelemetry = telemetryStruct != null && Fields(node).Any(f => f.Name == "telemetry"
                && f.Type is INamedTypeSymbol t && SymbolEqualityComparer.Default.Equals(t, telemetryStruct));
            var telemetryParam = withTelemetry ? "ref Telemetry telemetry, " : "";
            s.AppendLine($"{indent}    // Generated: advances every route's phase by time.dt, evaluates its waveform,");
            s.AppendLine($"{indent}    // applies its [Modulated] maths and writes its telemetry slot. A route whose");
            s.AppendLine($"{indent}    // base is derived (a note-tracked cutoff) overwrites its telemetry slot after");
            s.AppendLine($"{indent}    // applying the LFO itself.");
            s.AppendLine($"{indent}    public LfoLive StepLfos(in Params p, {telemetryParam}ref uint rng, in LfoTime time)");
            s.AppendLine($"{indent}    {{");
            s.AppendLine($"{indent}        var live = default(LfoLive);");
            foreach (var route in routes)
            {
                s.AppendLine();
                s.AppendLine($"{indent}        lfos.{route.Slot}Phase = LfoMath.WrapPhase(lfos.{route.Slot}Phase + LfoMath.Tau * p.{route.Path}.rate * time.dt);");
                s.AppendLine($"{indent}        live.{route.Slot}Lfo = LfoMath.Value(p.{route.Path}.type, lfos.{route.Slot}Phase, ref lfos.{route.Slot}Rand, ref rng, p.{route.Path}.rate, time.sampleRate, time.stepsPerSecond, p.{route.Path}.pulseWidth);");
                s.AppendLine($"{indent}        live.{route.Slot} = Apply{Cap(route.Slot)}(p.{route.Path}.value, p, live.{route.Slot}Lfo);");
                if (withTelemetry && route.HasTelemetrySlot)
                    s.AppendLine($"{indent}        telemetry.{route.Path} = live.{route.Slot};");
            }
            s.AppendLine();
            s.AppendLine($"{indent}        return live;");
            s.AppendLine($"{indent}    }}");
            s.AppendLine();

            // The per-route apply around a caller-supplied base.
            foreach (var route in routes)
            {
                s.AppendLine($"{indent}    // The {route.Path} route's [Modulated] maths around a caller-supplied base, clamped to");
                s.AppendLine($"{indent}    // the field's declared range: for the sites that sweep around a derived base.");
                s.AppendLine($"{indent}    public static float Apply{Cap(route.Slot)}(float baseValue, in Params p, float lfo) =>");
                s.AppendLine($"{indent}        math.clamp({ApplyExpression(route, "baseValue", $"p.{route.Path}.depth", "lfo")}, {Float(route.Min)}f, {Float(route.Max)}f);");
                s.AppendLine();
            }

            s.AppendLine($"{indent}    // Generated: zeroes the LFO state — a note-on's fresh phases, say. The xorshift");
            s.AppendLine($"{indent}    // stream is the caller's and reseeds itself from zero.");
            s.AppendLine($"{indent}    public void ResetLfos() => lfos = default;");

            s.AppendLine($"{indent}}}");
            for (var i = parts.Count; i > 0; i--)
            {
                indent = new string(' ', (i - 1) * 4);
                s.AppendLine($"{indent}}}");
            }
            if (namespaceName.Length > 0)
                s.AppendLine("}");

            return s.ToString();
        }

        // The apply expression per [Modulated] kind (see ModKind): the base swung by the depth
        // scaled LFO, clamped by the caller.
        static string ApplyExpression(Route route, string baseValue, string depth, string lfo) => route.Kind switch
        {
            0 => $"{baseValue} + {depth} * ({Float(route.Max)}f - {Float(route.Min)}f) * {lfo}", // Linear
            1 => $"{baseValue} + {depth} * {lfo}",                                               // Absolute
            2 => $"{baseValue} + {depth} * 0.5f * {lfo}",                                        // Span
            _ => $"{baseValue} * math.exp2({depth} * {lfo})"                                     // Octaves
        };

        static string Cap(string name) =>
            char.ToUpperInvariant(name[0]) + name.Substring(1);

        // A float literal that round-trips: the format 'R' keeps every digit a const's value needs.
        static string Float(float value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        // The 'unsafe' / 'readonly' modifiers the part is declared with, so the generated part
        // matches (a generated part may add modifiers the hand-written part has, not the reverse).
        static string StructModifiers(INamedTypeSymbol type)
        {
            var modifiers = "";
            foreach (var reference in type.DeclaringSyntaxReferences)
            {
                if (!(reference.GetSyntax() is TypeDeclarationSyntax declaration)) continue;
                if (declaration.Modifiers.Any(m => m.IsKind(SyntaxKind.UnsafeKeyword))) modifiers += "unsafe ";
                if (declaration.Modifiers.Any(m => m.IsKind(SyntaxKind.ReadOnlyKeyword))) modifiers += "readonly ";
                break;
            }
            return modifiers;
        }
    }
}
