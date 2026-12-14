using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Dffrnt.AudioKore.Analyzers
{
    // Materialises the "an instrument is just a node" convention (see node-instrument-design.md).
    //
    // A root node is a struct that implements IDspNode and has: a nested struct Params, a nested
    // struct Telemetry, and at least one [Source] field. For every root X the generator emits the
    // boilerplate the root would otherwise hand-write:
    //
    //   partial struct X
    //     ApplyParams(in Params)  the fan-out to every node state field, then PostAssign if defined
    //     Allocate / Release      over the IStatefulNode fields, then Seal / Bind (and the arena)
    //     partial struct Telemetry  one slot per node field that has a nested Telemetry
    //
    //   partial struct XRealtime    the IRealtime processor: the pending-params dance, Render wrapped
    //                               in the profiler marker and the in-Burst BlockTimer
    //   partial struct XControl     Configure (wire the root, Allocate), Dispose (Release, dispose
    //                               the [Source] buffers and the telemetry / timing handles),
    //                               OnMessage (X.Params -> SendData)
    //
    //   partial class XDriver       the per-[Source] sample buffers, the telemetry / timing handles,
    //                               BuildParams (settings.parameters), CreateInstance (bakes the clips)
    //
    // The hand-written root partial keeps: Render, the Params struct, the cross-node Telemetry
    // fields, PostAssign, and the driver partial's settings field plus its parameters / presets
    // views.
    [Generator(LanguageNames.CSharp)]
    public class InstrumentSourceGenerator : ISourceGenerator
    {
        const string DspNamespace = "Dffrnt.AudioKore.Dsp";
        const string SourcesNamespace = "Dffrnt.AudioKore.Sources";

        static readonly DiagnosticDescriptor NodeWithoutParam = new(
            "AK0003",
            "Node field without a matching param",
            "Field '{0}' of root node '{1}' has no matching field of type '{2}.Params' in its nested Params struct, or a field of a node's Params has no matching state field.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        static readonly DiagnosticDescriptor RootWithoutField = new(
            "AK0004",
            "Root node is missing a required field",
            "Root node '{0}' is missing field '{1}' of type '{2}', which the generated boundary needs.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        static readonly DiagnosticDescriptor NonUnmanagedParam = new(
            "AK0005",
            "Non-unmanaged field in a root's Params",
            "Field '{0}' of root node '{1}'s Params is not unmanaged; the parameter tree must stay sendable to the audio thread.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        static readonly DiagnosticDescriptor DriverMismatch = new(
            "AK0006",
            "Driver does not match the root node",
            "Driver '{0}' for root node '{1}' {2}.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public void Initialize(GeneratorInitializationContext context)
        {
        }

        public void Execute(GeneratorExecutionContext context)
        {
            var compilation = context.Compilation;
            var driverCandidates = new List<INamedTypeSymbol>();
            var roots = new List<(INamedTypeSymbol type, HashSet<string> sourceFields)>();
            foreach (var tree in compilation.SyntaxTrees)
            {
                if (!tree.FilePath.EndsWith(".cs")) continue;
                var root = tree.GetRoot(context.CancellationToken);
                var model = compilation.GetSemanticModel(tree);
                foreach (var declaration in root.DescendantNodes().OfType<StructDeclarationSyntax>())
                {
                    var symbol = model.GetDeclaredSymbol(declaration) as INamedTypeSymbol;
                    if (symbol == null) continue;
                    var sourceFields = SourceFieldNames(declaration);
                    if (!IsRoot(symbol, sourceFields)) continue;
                    roots.Add((symbol, sourceFields));
                }
                // The hand-written driver partials, resolved for the root detection in Emit.
                foreach (var classDeclaration in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    if (!classDeclaration.Identifier.ValueText.EndsWith("Driver")) continue;
                    var symbol = model.GetDeclaredSymbol(classDeclaration) as INamedTypeSymbol;
                    if (symbol != null) driverCandidates.Add(symbol);
                }
            }
            // Emitted in a second pass, so every driver candidate is collected before any root is
            // analysed (the root's own tree may be visited before the driver's).
            foreach (var (type, sourceFields) in roots)
                Emit(context, type, sourceFields, driverCandidates);
        }

        // The names of the fields this declaration marks with [Source] (read from syntax by
        // name, which is robust across Roslyn builds).
        static HashSet<string> SourceFieldNames(StructDeclarationSyntax declaration)
        {
            var names = new HashSet<string>();
            foreach (var field in declaration.Members.OfType<FieldDeclarationSyntax>())
            {
                if (!field.AttributeLists.Any(l => l.Attributes.Any(a => AttributeName(a.Name) == "Source")))
                    continue;
                foreach (var variable in field.Declaration.Variables)
                    names.Add(variable.Identifier.ValueText);
            }
            return names;
        }

        static string AttributeName(Microsoft.CodeAnalysis.CSharp.Syntax.NameSyntax name)
        {
            while (name is Microsoft.CodeAnalysis.CSharp.Syntax.QualifiedNameSyntax q)
                name = q.Right;
            return name.ToString();
        }

        // ------------------------------------------------------------------ detection

        static bool IsRoot(INamedTypeSymbol s, HashSet<string> sourceFields)
        {
            if (s.TypeKind != TypeKind.Struct) return false;
            if (!Implements(s, "IDspNode", DspNamespace)) return false;
            if (Nested(s, "Params") == null) return false;
            if (Nested(s, "Telemetry") == null) return false;
            return Fields(s).Any(f => sourceFields.Contains(f.Name));
        }

        // Walks the interface implementations (the type's own, then each one's).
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

        // The non-static fields of a type.
        static IEnumerable<IFieldSymbol> Fields(ITypeSymbol t) =>
            t.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic);

        // ------------------------------------------------------------------ model

        class Node
        {
            public IFieldSymbol State;      // the root's state field (m_EngineA)
            public IFieldSymbol Param;      // the root's Params field (engineA)
            public bool Stateful;          // the node type implements IStatefulNode
            public bool HasTelemetry;      // the node type has a nested Telemetry
        }

        class Root
        {
            public INamedTypeSymbol Type;
            public INamedTypeSymbol Params;
            public List<Node> Nodes = new();
            public List<IFieldSymbol> Sources = new(); // [Source] fields, in declaration order
            public IFieldSymbol Memory;
            public IFieldSymbol Initial;
            public IFieldSymbol TelemetryRef;
            public IFieldSymbol Sections;
            public IFieldSymbol SampleRate;
            public bool HasPostAssign;
            public bool HasDefaultParams;
            public INamedTypeSymbol Driver;
            public IFieldSymbol Settings;
        }

        static Root Analyze(GeneratorExecutionContext context, INamedTypeSymbol type, HashSet<string> sourceFields, List<INamedTypeSymbol> driverCandidates)
        {
            var r = new Root
            {
                Type = type,
                Params = Nested(type, "Params")
            };

            // The node state fields, each matched with its param field (the field of the node's
            // nested Params). A mismatch in either direction is a diagnostic.
            foreach (var state in Fields(type).Where(f => f.Type is INamedTypeSymbol t && t.TypeKind == TypeKind.Struct && Implements(t, "IDspNode", DspNamespace)))
            {
                var nodeType = (INamedTypeSymbol)state.Type;
                // The param field is named after the state field (m_EngineA -> engineA). Matching by
                // name is what disambiguates repeated node types (engineA / engineB are both SpaceEngine).
                var param = Fields(r.Params)
                    .FirstOrDefault(f => f.Name == ParamNameFor(state.Name)
                        && f.Type is INamedTypeSymbol p
                        && p.TypeKind == TypeKind.Struct
                        && p.Name == "Params"
                        && p.ContainingType != null
                        && SymbolEqualityComparer.Default.Equals(p.ContainingType, nodeType));
                if (param == null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(NodeWithoutParam, state.Locations[0],
                        state.Name, type.Name, nodeType.Name));
                    continue;
                }
                r.Nodes.Add(new Node
                {
                    State = state,
                    Param = param,
                    Stateful = Implements(nodeType, "IStatefulNode", DspNamespace),
                    HasTelemetry = Nested(nodeType, "Telemetry") != null
                });
            }
            foreach (var param in Fields(r.Params))
            {
                if (!(param.Type is INamedTypeSymbol p) || p.TypeKind != TypeKind.Struct || p.Name != "Params" || p.ContainingType == null) continue;
                var nodeType = p.ContainingType;
                if (nodeType.TypeKind != TypeKind.Struct || !Implements(nodeType, "IDspNode", DspNamespace)) continue;
                if (!r.Nodes.Any(n => SymbolEqualityComparer.Default.Equals(n.Param, param)))
                    context.ReportDiagnostic(Diagnostic.Create(NodeWithoutParam, param.Locations[0],
                        param.Name, type.Name, nodeType.Name));
            }

            // The [Source] fields, in declaration order (the driver bakes them, in the same order,
            // from the settings asset's clips array).
            r.Sources = Fields(type).Where(f => sourceFields.Contains(f.Name)).ToList();

            // The fields the generated boundary wires through (matched by the convention names).
            r.Memory = Fields(type).FirstOrDefault(f => f.Name == "m_Memory" && f.Type.Name == "AudioMemory");
            r.Initial = Fields(type).FirstOrDefault(f =>
                f.Name == "initial" && f.Type is INamedTypeSymbol t && SymbolEqualityComparer.Default.Equals(t, r.Params));
            r.TelemetryRef = Fields(type).FirstOrDefault(f => f.Name == "telemetry");
            r.Sections = Fields(type).FirstOrDefault(f => f.Name == "sections" && f.Type.Name == "SectionTimes");
            r.SampleRate = Fields(type).FirstOrDefault(f => f.Name == "m_SampleRate" && f.Type.Name == "Int32");
            r.HasPostAssign = type.GetMembers("PostAssign").OfType<IMethodSymbol>().Any();
            r.HasDefaultParams = r.Params.GetMembers("Default").OfType<IPropertySymbol>().Any(p => p.IsStatic);

            // The hand-written driver partial: class XDriver : InstrumentDriver<X, X.Params> with a
            // settings field (an InstrumentSettings<X.Params>): a parameters member of type X.Params,
            // a clips array for the [Source] fields, and a GetSourceClip(int) accessor.
            r.Driver = driverCandidates
                .FirstOrDefault(t => t.TypeKind == TypeKind.Class
                    && t.Name == type.Name + "Driver"
                    && t.BaseType is INamedTypeSymbol b
                    && b.Name == "InstrumentDriver"
                    && b.TypeArguments.Length == 2
                    && b.TypeArguments[0].Name == type.Name);
            if (r.Driver != null)
                r.Settings = Fields(r.Driver).FirstOrDefault(f => f.Name == "settings");

            return r;
        }

        // ------------------------------------------------------------------ unmanaged check

        static void CheckUnmanaged(GeneratorExecutionContext context, Root r)
        {
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var field in Fields(r.Params))
                CheckType(field.Type, field);

            void CheckType(ITypeSymbol type, ISymbol location)
            {
                if (type is INamedTypeSymbol n)
                {
                    if (n.TypeKind == TypeKind.Enum) return;
                    if (n.TypeKind != TypeKind.Struct)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(NonUnmanagedParam, location.Locations[0],
                            location.Name, r.Type.Name));
                        return;
                    }
                    if (!seen.Add(n)) return;
                    foreach (var f in Fields(n))
                        CheckType(f.Type, f);
                    return;
                }
                if (type is IArrayTypeSymbol a) { CheckType(a.ElementType, location); return; }
                // Pointer types are treated as unmanaged (a root's Params never holds one).
            }
        }

        // ------------------------------------------------------------------ emission

        static void Emit(GeneratorExecutionContext context, INamedTypeSymbol type, HashSet<string> sourceFields, List<INamedTypeSymbol> driverCandidates)
        {
            var r = Analyze(context, type, sourceFields, driverCandidates);
            CheckUnmanaged(context, r);

            var required = new (IFieldSymbol field, string name, string typeName)[]
            {
                (r.Memory, "m_Memory", "AudioMemory"),
                (r.Initial, "initial", "Params"),
                (r.TelemetryRef, "telemetry", "NativeReference<Telemetry>"),
                (r.Sections, "sections", "SectionTimes")
            };
            var missing = required.Where(x => x.field == null).ToList();
            if (missing.Count > 0)
            {
                foreach (var m in missing)
                    context.ReportDiagnostic(Diagnostic.Create(RootWithoutField, r.Type.Locations[0],
                        r.Type.Name, m.name, m.typeName));
                return; // the root is not wired up; emit nothing
            }

            // The driver, if one matches; the driver partial is skipped (with a diagnostic) when not.
            var driverOk = true;
            if (r.Driver == null || r.Settings == null)
            {
                context.ReportDiagnostic(Diagnostic.Create(DriverMismatch, r.Type.Locations[0],
                    r.Type.Name, r.Type.Name, r.Driver == null
                        ? $"has no driver class {r.Type.Name}Driver : InstrumentDriver<{r.Type.Name}, {r.Type.Name}.Params>"
                        : "defines no 'settings' field"));
                driverOk = false;
            }
            else
            {
                var settingsType = (INamedTypeSymbol)r.Settings.Type;
                var parameters = MemberOfType(settingsType, "parameters");
                if (parameters == null || !SymbolEqualityComparer.Default.Equals(parameters, r.Params))
                {
                    context.ReportDiagnostic(Diagnostic.Create(DriverMismatch, r.Settings.Locations[0],
                        r.Driver.Name, r.Type.Name,
                        $"its settings type has no 'parameters' member of type {r.Type.Name}.Params"));
                    driverOk = false;
                }
                if (MemberOfType(settingsType, "clips") == null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(DriverMismatch, r.Settings.Locations[0],
                        r.Driver.Name, r.Type.Name,
                        "its settings type has no 'clips' array for the [Source] fields"));
                    driverOk = false;
                }
            }

            context.AddSource($"Instrument.{r.Type.Name}.Nodes.g.cs",
                Src(EmitRoot(r)));
            context.AddSource($"Instrument.{r.Type.Name}.Realtime.g.cs",
                Src(EmitRealtime(r)));
            if (driverOk)
                context.AddSource($"Instrument.{r.Type.Name}.Driver.g.cs",
                    Src(EmitDriver(r)));
        }

        // SourceText with an explicit encoding, so AddSource accepts it across Roslyn builds.
        static SourceText Src(string text) => SourceText.From(text, Encoding.UTF8);

        // The type of the first field or property named `name` in `t`, or null.
        static ITypeSymbol MemberOfType(INamedTypeSymbol t, string name)
        {
            foreach (var m in t.GetMembers(name))
            {
                if (m is IFieldSymbol f) return f.Type;
                if (m is IPropertySymbol p) return p.Type;
            }
            return null;
        }

        // The namespace the generated files live in (the root's own).
        static string NamespaceOf(Root r) => r.Type.ContainingNamespace?.ToDisplayString() ?? "";

        // sourceA -> A (the driver's per-source buffer and clip names).
        static string SourceSuffix(IFieldSymbol source) => source.Name.Substring("source".Length);

        // m_EngineA -> engineA (the param field's name is the state field's name minus the m_ prefix).
        static string ParamNameFor(string stateName)
        {
            var name = stateName.StartsWith("m_") ? stateName.Substring(2) : stateName;
            return char.ToLowerInvariant(name[0]) + name.Substring(1);
        }

        // The params<->telemetry leaf pairs: walked in parallel over the two trees, pairing a params
        // float with a same-named telemetry float, an enum with a same-named telemetry int (the
        // enum's live meaning — e.g. the gate arp's playhead cell), and recursing into a
        // params struct with a same-named telemetry struct. The path is the param's serialized path
        // under the settings asset; the expression reads it from the driver's LiveTelemetry.
        //
        // The walk starts per node (not at the root's Telemetry struct): the root's telemetry slots
        // are emitted by this same generator run, so they are not visible in the compilation's
        // symbols — but each node's own Telemetry struct is hand-written and visible. The root's
        // own swept values (its cross-node [Modulated] fields) are walked against the root's
        // hand-written Telemetry partial: the same symbol the node slots are missing from, which
        // is what keeps the node params from pairing twice.
        static List<(string path, string expr)> LiveEntries(Root r)
        {
            var entries = new List<(string path, string expr)>();
            foreach (var n in r.Nodes)
            {
                if (!n.HasTelemetry) continue;
                var telemetry = Nested((INamedTypeSymbol)n.State.Type, "Telemetry");
                if (telemetry == null) continue;
                WalkLive((INamedTypeSymbol)n.Param.Type, telemetry, "parameters." + n.Param.Name, entries);
                // The node telemetry's own scalars (the playing grain count, say) are also
                // addressable directly, as "telemetry.<node>.<field>" — readouts with no
                // params twin to pair with.
                foreach (var f in Fields(telemetry))
                {
                    var path = "telemetry." + n.Param.Name + "." + f.Name;
                    if (f.Type.SpecialType == SpecialType.System_Single || f.Type.SpecialType == SpecialType.System_Int32)
                        entries.Add((path, "LiveTelemetry." + n.Param.Name + "." + f.Name));
                    else if (f.Type.SpecialType == SpecialType.System_Int64)
                        entries.Add((path, "(float)LiveTelemetry." + n.Param.Name + "." + f.Name));
                }
            }

            // The root's own fields against the hand-written Telemetry partial: its cross-node
            // floats (the live swept mix, say) pair the same way a node's do. The node slots are
            // absent from this symbol, so node params cannot double-pair here.
            var rootTelemetry = Nested(r.Type, "Telemetry");
            if (rootTelemetry != null)
                WalkLive((INamedTypeSymbol)r.Params, rootTelemetry, "parameters", entries);

            // The root telemetry's own cross-node scalars are also addressable directly, as
            // "telemetry.<name>" — readouts with no params twin to pair with (the per-engine
            // CPU shares, say). Whole numbers convert, so ints and longs read live too.
            if (rootTelemetry != null)
                foreach (var f in Fields(rootTelemetry))
                {
                    var path = "telemetry." + f.Name;
                    if (f.Type.SpecialType == SpecialType.System_Single)
                        entries.Add((path, "LiveTelemetry." + f.Name));
                    else if (f.Type.SpecialType == SpecialType.System_Int32)
                        entries.Add((path, "LiveTelemetry." + f.Name));
                    else if (f.Type.SpecialType == SpecialType.System_Int64)
                        entries.Add((path, "(float)LiveTelemetry." + f.Name));
                }
            return entries;
        }

        static void WalkLive(INamedTypeSymbol paramsType, INamedTypeSymbol telemetryType, string prefix, List<(string path, string expr)> entries)
        {
            const string k_Root = "parameters.";
            foreach (var f in Fields(paramsType))
            {
                var path = prefix + "." + f.Name;
                if (f.Type.SpecialType == SpecialType.System_Single)
                {
                    var paired = Fields(telemetryType).FirstOrDefault(t => t.Name == f.Name && t.Type.SpecialType == SpecialType.System_Single);
                    if (paired != null)
                        entries.Add((path, "LiveTelemetry." + path.Substring(k_Root.Length)));
                }
                else if (f.Type.TypeKind == TypeKind.Enum)
                {
                    // An enum pairs with a same-named telemetry int (its live meaning, not the
                    // set value — e.g. the gate arp's pattern-playhead cell).
                    var paired = Fields(telemetryType).FirstOrDefault(t => t.Name == f.Name && t.Type.SpecialType == SpecialType.System_Int32);
                    if (paired != null)
                        entries.Add((path, "LiveTelemetry." + path.Substring(k_Root.Length)));
                }
                else if (f.GetAttributes().Any(a => a.AttributeClass?.Name == "ModulatedAttribute")
                    && f.Type is INamedTypeSymbol mod && mod.TypeKind == TypeKind.Struct)
                {
                    // A [Modulated] swept-value struct collapses to one live number: its 'value'
                    // field pairs with the telemetry float of the same name, and the resolver key is
                    // the value field's serialized path (what the value slider is bound to).
                    var paired = Fields(telemetryType).FirstOrDefault(t => t.Name == f.Name && t.Type.SpecialType == SpecialType.System_Single);
                    if (paired != null)
                        entries.Add((path + ".value", "LiveTelemetry." + path.Substring(k_Root.Length)));
                }
                else if (f.Type is INamedTypeSymbol pt && pt.TypeKind == TypeKind.Struct)
                {
                    var paired = Fields(telemetryType).FirstOrDefault(t => t.Name == f.Name && t.Type is INamedTypeSymbol tt && tt.TypeKind == TypeKind.Struct);
                    if (paired != null)
                        WalkLive(pt, (INamedTypeSymbol)((IFieldSymbol)paired).Type, path, entries);
                }
            }
        }

        static string EmitRoot(Root r)
        {
            var usings = new SortedSet<string> { DspNamespace, "Unity.Collections" };
            foreach (var n in r.Nodes)
            {
                var t = (INamedTypeSymbol)n.State.Type;
                if (t.ContainingNamespace != null)
                    usings.Add(t.ContainingNamespace.ToDisplayString());
            }

            var s = new System.Text.StringBuilder();
            s.AppendLine("// <auto-generated/> Generated by InstrumentSourceGenerator. Do not edit.");
            foreach (var u in usings)
                s.AppendLine($"using {u};");
            s.AppendLine();
            s.AppendLine($"namespace {NamespaceOf(r)}");
            s.AppendLine("{");
            s.AppendLine($"    partial struct {r.Type.Name}");
            s.AppendLine("    {");

            // ApplyParams: the fan-out, then the policy hook if the root defines one.
            s.AppendLine("        // Generated: fans the parameter tree out to the child nodes, then the policy hook.");
            s.AppendLine("        public void ApplyParams(in Params p)");
            s.AppendLine("        {");
            foreach (var n in r.Nodes)
                s.AppendLine($"            {n.State.Name}.p = p.{n.Param.Name};");
            if (r.HasPostAssign)
                s.AppendLine("            PostAssign(p);");
            s.AppendLine("        }");
            s.AppendLine();

            // Allocate: reserve the arena, build every node (stateful nodes over the shared arena,
            // stateless ones from their params), then seal and bind.
            s.AppendLine("        // Generated: builds every node from the initial params over the shared arena.");
            s.AppendLine("        public void Allocate(int sampleRate, int blockFrames)");
            s.AppendLine("        {");
            if (r.SampleRate != null)
                s.AppendLine("            m_SampleRate = sampleRate;");
            s.AppendLine("            m_Memory = new AudioMemory(sampleRate * 8, Allocator.Persistent);");
            s.AppendLine();
            foreach (var n in r.Nodes)
            {
                if (!n.Stateful) continue;
                s.AppendLine($"            {n.State.Name} = default;");
                s.AppendLine($"            {n.State.Name}.p = initial.{n.Param.Name};");
                s.AppendLine($"            {n.State.Name}.Allocate(sampleRate, blockFrames, ref m_Memory);");
                s.AppendLine();
            }
            foreach (var n in r.Nodes)
            {
                if (n.Stateful) continue;
                s.AppendLine($"            {n.State.Name} = new {n.State.Type.Name}(sampleRate, initial.{n.Param.Name});");
            }
            s.AppendLine("            m_Memory.Seal();");
            foreach (var n in r.Nodes)
                if (n.Stateful)
                    s.AppendLine($"            {n.State.Name}.Bind(m_Memory);");
            s.AppendLine("        }");
            s.AppendLine();

            // Release: free the stateful nodes, then the arena (which owns their slices).
            s.AppendLine("        // Generated: releases the stateful nodes and the shared arena.");
            s.AppendLine("        public void Release()");
            s.AppendLine("        {");
            foreach (var n in r.Nodes)
                if (n.Stateful)
                    s.AppendLine($"            {n.State.Name}.Release();");
            s.AppendLine("            if (m_Memory.IsCreated) m_Memory.Dispose();");
            s.AppendLine("        }");
            s.AppendLine();

            // The Telemetry slots: one per node field that has its own Telemetry.
            s.AppendLine("        // Generated: one telemetry slot per child node, keyed by the param field name.");
            s.AppendLine("        partial struct Telemetry");
            s.AppendLine("        {");
            foreach (var n in r.Nodes)
                if (n.HasTelemetry)
                    s.AppendLine($"            public {n.State.Type.Name}.Telemetry {n.Param.Name};");
            s.AppendLine("        }");

            s.AppendLine("    }");
            s.AppendLine("}");
            return s.ToString();
        }

        static string EmitRealtime(Root r)
        {
            var name = r.Type.Name;
            var s = new System.Text.StringBuilder();
            s.AppendLine("// <auto-generated/> Generated by InstrumentSourceGenerator. Do not edit.");
            s.AppendLine($"using {DspNamespace};");
            s.AppendLine($"using {SourcesNamespace};");
            s.AppendLine("using Unity.Burst;");
            s.AppendLine("using Unity.Collections;");
            s.AppendLine("using Unity.IntegerTime;");
            s.AppendLine("using Unity.Profiling;");
            s.AppendLine("using UnityEngine.Audio;");
            s.AppendLine("using static UnityEngine.Audio.ProcessorInstance;");
            s.AppendLine();
            s.AppendLine($"namespace {NamespaceOf(r)}");
            s.AppendLine("{");
            s.AppendLine("    [BurstCompile(CompileSynchronously = true)]");
            s.AppendLine($"    public partial struct {name}Realtime : GeneratorInstance.IRealtime");
            s.AppendLine("    {");
            s.AppendLine($"        internal {name} instrument;");
            foreach (var source in r.Sources)
                s.AppendLine($"        internal SampleSource {source.Name};");
            s.AppendLine($"        internal NativeReference<{name}.Telemetry> telemetry;");
            s.AppendLine($"        internal {name}.Params parameters;");
            s.AppendLine("        internal ProfilerMarker renderMarker;");
            s.AppendLine("        internal NativeReference<BlockTiming> timing;");
            s.AppendLine("        // The live capture ring: the last few seconds of rendered output, stereo, written");
            s.AppendLine("        // every block so a tool can snapshot recent audio at any time.");
            s.AppendLine("        internal NativeArray<float> capture;");
            s.AppendLine("        internal NativeReference<CaptureHead> captureHead;");
            s.AppendLine("        internal int sampleRate;");
            s.AppendLine();
            s.AppendLine($"        {name}.Params m_Pending;");
            s.AppendLine("        bool m_HasPending;");
            s.AppendLine("        BlockTimer m_Timer;");
            s.AppendLine();
            s.AppendLine("        public bool isFinite => false;");
            s.AppendLine("        public bool isRealtime => false;");
            s.AppendLine("        public DiscreteTime? length => null;");
            s.AppendLine();
            s.AppendLine("        public void Update(UpdatedDataContext context, Pipe pipe)");
            s.AppendLine("        {");
            s.AppendLine("            foreach (var element in pipe.GetAvailableData(context))");
            s.AppendLine("            {");
            s.AppendLine($"                if (element.TryGetData(out {name}.Params p))");
            s.AppendLine("                {");
            s.AppendLine("                    m_Pending = p;");
            s.AppendLine("                    m_HasPending = true;");
            s.AppendLine("                }");
            s.AppendLine("            }");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        [BurstDiscard]");
            s.AppendLine("        static void SetToFalseIfNotRunningInBurst(ref bool inBurst) => inBurst = false;");
            s.AppendLine();
            s.AppendLine("        public static void CheckIsBurst()");
            s.AppendLine("        {");
            s.AppendLine("            bool isRunningInBurst = true;");
            s.AppendLine("            SetToFalseIfNotRunningInBurst(ref isRunningInBurst);");
            s.AppendLine("            UnityEngine.Debug.Assert(isRunningInBurst);");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        public GeneratorInstance.Result Process(in RealtimeContext context, Pipe pipe, ChannelBuffer buffer, GeneratorInstance.Arguments args)");
            s.AppendLine("        {");
            s.AppendLine("            // The Burst boundary: the render must be Burst-compiled (this entry point is");
            s.AppendLine("            // Burst-compiled, so the discard-based check below only passes under Burst).");
            s.AppendLine("            CheckIsBurst();");
            s.AppendLine("            m_Timer.Begin();");
            s.AppendLine();
            s.AppendLine("            if (m_HasPending)");
            s.AppendLine("            {");
            s.AppendLine("                parameters = m_Pending;");
            s.AppendLine("                m_HasPending = false;");
            s.AppendLine("            }");
            s.AppendLine();
            s.AppendLine("            renderMarker.Begin();");
            s.AppendLine("            instrument.Render(buffer, buffer.frameCount, context.dspTime, parameters);");
            s.AppendLine("            renderMarker.End();");
            s.AppendLine();
            s.AppendLine("            m_Timer.End(buffer.frameCount, sampleRate, instrument.sections);");
            s.AppendLine("            if (timing.IsCreated) timing.Value = m_Timer.published;");
            s.AppendLine("            CaptureIntoRing(buffer);");
            s.AppendLine();
            s.AppendLine("            return buffer.frameCount;");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        // Copies this block into the capture ring (left at [0..ring), right after it) and");
            s.AppendLine("        // advances the published head, so the main thread can always read the last N");
            s.AppendLine("        // seconds. A few hundred indexed writes per block — noise next to the render.");
            s.AppendLine("        void CaptureIntoRing(ChannelBuffer buffer)");
            s.AppendLine("        {");
            s.AppendLine("            if (!capture.IsCreated || !captureHead.IsCreated) return;");
            s.AppendLine("            var head = captureHead.Value;");
            s.AppendLine("            var ring = head.ring;");
            s.AppendLine("            if (ring <= 0 || ring * 2 > capture.Length) return;");
            s.AppendLine("            var frames = buffer.frameCount;");
            s.AppendLine("            var channels = buffer.channelCount;");
            s.AppendLine("            for (var i = 0; i < frames; i++)");
            s.AppendLine("            {");
            s.AppendLine("                var w = head.write + i;");
            s.AppendLine("                if (w >= ring) w -= ring;");
            s.AppendLine("                capture[w] = channels > 0 ? buffer[0, i] : 0f;");
            s.AppendLine("                capture[ring + w] = channels > 1 ? buffer[1, i] : buffer[0, i];");
            s.AppendLine("            }");
            s.AppendLine("            head.write += frames;");
            s.AppendLine("            if (head.write >= ring) head.write -= ring;");
            s.AppendLine("            head.frames += frames;");
            s.AppendLine("            captureHead.Value = head;");
            s.AppendLine("        }");
            s.AppendLine("    }");
            s.AppendLine();
            s.AppendLine($"    public partial struct {name}Control : GeneratorInstance.IControl<{name}Realtime>");
            s.AppendLine("    {");
            s.AppendLine($"        public void Configure(ControlContext context, ref {name}Realtime realtime, in AudioFormat format,");
            s.AppendLine("            out GeneratorInstance.Setup setup, ref GeneratorInstance.Properties properties)");
            s.AppendLine("        {");
            s.AppendLine("            realtime.sampleRate = format.sampleRate;");
            s.AppendLine();
            s.AppendLine("            realtime.instrument.Release();");
            s.AppendLine("            var inst = realtime.instrument;");
            foreach (var source in r.Sources)
                s.AppendLine($"            inst.{source.Name} = realtime.{source.Name};");
            s.AppendLine("            inst.initial = realtime.parameters;");
            s.AppendLine("            inst.telemetry = realtime.telemetry;");
            s.AppendLine("            inst.Allocate(format.sampleRate, format.bufferFrameCount);");
            s.AppendLine("            realtime.instrument = inst;");
            s.AppendLine();
            s.AppendLine("            setup = new GeneratorInstance.Setup(format.speakerMode, format.sampleRate);");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine($"        public void Dispose(ControlContext context, ref {name}Realtime realtime)");
            s.AppendLine("        {");
            s.AppendLine("            realtime.instrument.Release();");
            s.AppendLine();
            s.AppendLine("            // The shared native handles are owned here (the framework's teardown point, where the");
            s.AppendLine("            // audio job can no longer run). A copied handle can outlive its allocation, so dispose defensively.");
            foreach (var source in r.Sources)
                s.AppendLine($"            DisposeSafe(realtime.{source.Name}.ActiveBuffer);");
            s.AppendLine("            DisposeSafe(realtime.telemetry);");
            s.AppendLine("            DisposeSafe(realtime.timing);");
            s.AppendLine("            DisposeSafe(realtime.capture);");
            s.AppendLine("            DisposeSafe(realtime.captureHead);");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        static void DisposeSafe<T>(NativeArray<T> handle) where T : unmanaged");
            s.AppendLine("        {");
            s.AppendLine("            if (!handle.IsCreated) return;");
            s.AppendLine("            try { handle.Dispose(); }");
            s.AppendLine("            catch (System.ObjectDisposedException) { }");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        static void DisposeSafe<T>(NativeReference<T> handle) where T : unmanaged");
            s.AppendLine("        {");
            s.AppendLine("            if (!handle.IsCreated) return;");
            s.AppendLine("            try { handle.Dispose(); }");
            s.AppendLine("            catch (System.ObjectDisposedException) { }");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        public void Update(ControlContext context, Pipe pipe) { }");
            s.AppendLine();
            s.AppendLine("        public Response OnMessage(ControlContext context, Pipe pipe, Message message)");
            s.AppendLine("        {");
            s.AppendLine($"            if (message.Is<{name}.Params>())");
            s.AppendLine("            {");
            s.AppendLine($"                pipe.SendData(context, message.Get<{name}.Params>());");
            s.AppendLine("                return Response.Handled;");
            s.AppendLine("            }");
            s.AppendLine();
            s.AppendLine("            return Response.Unhandled;");
            s.AppendLine("        }");
            s.AppendLine("    }");
            s.AppendLine("}");
            return s.ToString();
        }

        static string EmitDriver(Root r)
        {
            var name = r.Type.Name;
            var s = new System.Text.StringBuilder();
            s.AppendLine("// <auto-generated/> Generated by InstrumentSourceGenerator. Do not edit.");
            s.AppendLine($"using {SourcesNamespace};");
            s.AppendLine($"using {DspNamespace};");
            s.AppendLine("using Unity.Collections;");
            s.AppendLine("using UnityEngine;");
            s.AppendLine("using UnityEngine.Audio;");
            s.AppendLine("using static UnityEngine.Audio.ProcessorInstance;");
            s.AppendLine();
            s.AppendLine($"namespace {NamespaceOf(r)}");
            s.AppendLine("{");
            s.AppendLine($"    public partial class {name}Driver");
            s.AppendLine("    {");
            foreach (var source in r.Sources)
                s.AppendLine($"        NativeArray<float> m_Sample{SourceSuffix(source)};");
            s.AppendLine($"        NativeReference<{name}.Telemetry> m_Telemetry;");
            s.AppendLine("        NativeReference<BlockTiming> m_Timing;");
            s.AppendLine("        NativeArray<float> m_CaptureRing;   // the live capture: stereo, 3 seconds");
            s.AppendLine("        NativeReference<CaptureHead> m_CaptureHead;");
            s.AppendLine();
            s.AppendLine($"        public {name}.Telemetry LiveTelemetry => m_Telemetry.IsCreated ? m_Telemetry.Value : default;");
            s.AppendLine();
            s.AppendLine("        public BlockTiming LiveTiming => m_Timing.IsCreated ? m_Timing.Value : default;");
            s.AppendLine();
            s.AppendLine("        public override bool TryLiveTiming(out BlockTiming timing)");
            s.AppendLine("        {");
            s.AppendLine("            timing = m_Timing.IsCreated ? m_Timing.Value : default;");
            s.AppendLine("            return m_Timing.IsCreated;");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        // The live capture: the ring always holds the last ~3 seconds of the rendered");
            s.AppendLine("        // output; read it behind CaptureHead.write for a snapshot.");
            s.AppendLine("        public NativeArray<float> CaptureRing => m_CaptureRing.IsCreated ? m_CaptureRing : default;");
            s.AppendLine("        public CaptureHead CaptureHead => m_CaptureHead.IsCreated ? m_CaptureHead.Value : default;");
            s.AppendLine();

            // The params<->telemetry pairing, walked in parallel over both trees (the telemetry tree
            // mirrors the params tree field-for-field): the settings UI's live-modulation markers
            // resolve a param's serialized path to its live value through this.
            s.AppendLine("        // Generated: the params<->telemetry pairing (same field names, same shape).");
            s.AppendLine("        public override bool TryLive(string paramsPath, out float value)");
            s.AppendLine("        {");
            s.AppendLine("            switch (paramsPath)");
            s.AppendLine("            {");
            foreach (var entry in LiveEntries(r))
                s.AppendLine($"                case \"{entry.path}\": value = {entry.expr}; return true;");
            s.AppendLine("            }");
            s.AppendLine("            value = 0f;");
            s.AppendLine("            return false;");
            s.AppendLine("        }");
            s.AppendLine();

            var samples = r.Sources.Select((source, i) => $"index == {i} ? m_Sample{SourceSuffix(source)}")
                .Aggregate((a, b) => $"{a} : {b}");
            s.AppendLine($"        public NativeArray<float> GetSourceSamples(int index) => {samples} : default;");
            s.AppendLine();

            // The driver's copies of the shared handles, dropped after a stop (the framework's
            // Dispose frees the allocation; these copies would otherwise dangle and throw on the
            // next IsCreated read). Plain assignments, so no dangling-handle access.
            s.AppendLine("        protected override void DropStaleHandles()");
            s.AppendLine("        {");
            foreach (var source in r.Sources)
                s.AppendLine($"            m_Sample{SourceSuffix(source)} = default;");
            s.AppendLine("            m_Telemetry = default;");
            s.AppendLine("            m_Timing = default;");
            s.AppendLine("            m_CaptureRing = default;");
            s.AppendLine("            m_CaptureHead = default;");
            s.AppendLine("        }");
            s.AppendLine();

            var buildParams = r.HasDefaultParams
                ? $"        protected override {name}.Params BuildParams() => settings == null ? {name}.Params.Default : settings.parameters;"
                : $"        protected override {name}.Params BuildParams() => settings == null ? default : settings.parameters;";
            s.AppendLine(buildParams);
            s.AppendLine();
            s.AppendLine("        public override GeneratorInstance CreateInstance(ControlContext context, AudioFormat? nestedConfiguration, GeneratorInstance.CreationParameters creationParameters)");
            s.AppendLine("        {");
            s.AppendLine("            // A previous instance's handles were released by the framework's Dispose, which leaves our");
            s.AppendLine("            // copies with stale IsCreated flags. Drop them so everything below is recreated fresh.");
            foreach (var source in r.Sources)
                s.AppendLine($"            m_Sample{SourceSuffix(source)} = default;");
            s.AppendLine("            m_Telemetry = default;");
            s.AppendLine("            m_Timing = default;");
            s.AppendLine("            m_CaptureRing = default;");
            s.AppendLine("            m_CaptureHead = default;");
            s.AppendLine();
            s.AppendLine($"            m_Telemetry = new NativeReference<{name}.Telemetry>(Allocator.Persistent);");
            s.AppendLine("            m_Timing = new NativeReference<BlockTiming>(Allocator.Persistent);");
            s.AppendLine("            m_CaptureRing = new NativeArray<float>(SampleRate * 3 * 2, Allocator.Persistent);");
            s.AppendLine("            m_CaptureHead = new NativeReference<CaptureHead>(Allocator.Persistent);");
            s.AppendLine("            m_CaptureHead.Value = new CaptureHead { ring = SampleRate * 3 };");
            s.AppendLine();
            s.AppendLine($"            var realtime = new {name}Realtime");
            s.AppendLine("            {");
            for (var i = 0; i < r.Sources.Count; i++)
                s.AppendLine($"                {r.Sources[i].Name} = BakeSource(GetSourceClip({i}), ref m_Sample{SourceSuffix(r.Sources[i])}),");
            s.AppendLine("                telemetry = m_Telemetry,");
            s.AppendLine("                timing = m_Timing,");
            s.AppendLine("                capture = m_CaptureRing,");
            s.AppendLine("                captureHead = m_CaptureHead,");
            s.AppendLine("                parameters = BuildParams(),");
            s.AppendLine("                renderMarker = RenderMarker");
            s.AppendLine("            };");
            s.AppendLine();
            s.AppendLine($"            return context.AllocateGenerator(realtime, new {name}Control(), nestedConfiguration, creationParameters);");
            s.AppendLine("        }");
            s.AppendLine();
            s.AppendLine("        // Bakes a clip to mono. A slot with no clip is a silent one-sample table, so the engine always has a source.");
            s.AppendLine("        SampleSource BakeSource(AudioClip clip, ref NativeArray<float> samples)");
            s.AppendLine("        {");
            s.AppendLine("            if (samples.IsCreated) samples.Dispose();");
            s.AppendLine();
            s.AppendLine("            var producer = new ClipSampleProducer { clip = clip };");
            s.AppendLine("            var length = producer.Length(SampleRate);");
            s.AppendLine("            samples = new NativeArray<float>(length, Allocator.Persistent);");
            s.AppendLine("            producer.Produce(samples, SampleRate);");
            s.AppendLine("            return new SampleSource(samples, default, 0, length);");
            s.AppendLine("        }");
            s.AppendLine("    }");
            s.AppendLine("}");
            return s.ToString();
        }
    }
}
