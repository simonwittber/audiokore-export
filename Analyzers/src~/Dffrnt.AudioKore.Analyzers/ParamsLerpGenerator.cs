using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Dffrnt.AudioKore.Analyzers
{
    // Generates the Lerp every param struct would otherwise hand-write, following the convention
    // the hand-written ones follow:
    //
    //   var t = b;                        // everything snaps to 'b' by default
    //   t.x = math.lerp(a.x, b.x, k);     // floats and float vectors slide
    //   t.x = T.Lerp(a.x, b.x, k);        // nested structs delegate when they have their own Lerp
    //   for (...) t.values[i] = ...;      // fixed float buffers lerp element-wise
    //   t.mix = BypassMix.Lerp(...);      // a bool 'bypass' next to a float 'mix' crossfades, so a
    //                                     // bypassed side fades out as mix 0 instead of switching
    //
    // Whole choices (bools, enums, integers) and nested structs without a Lerp snap to 'b'.
    // A struct that already defines a static Lerp (ModMatrix lerps only the route depths, StepPattern
    // glides its steps) is left alone, as is a struct with nothing to slide.
    //
    // Note: type checks accept both symbol-name spellings — ITypeSymbol.Name returns the CLR name
    // of predefined types (Single, Int32, ...) in some Roslyn hosts, the C# name (float, int, ...)
    // in others — and guard a few members that not every build exposes (IFieldSymbol.IsPublic,
    // IMethodSymbol.ParameterList, IArrayTypeSymbol.IsPointer).
    [Generator(LanguageNames.CSharp)]
    public class ParamsLerpGenerator : ISourceGenerator
    {
        const string BypassMix = "Dffrnt.AudioKore.Dsp.BypassMix";

        public void Initialize(GeneratorInitializationContext context)
        {
        }

        public void Execute(GeneratorExecutionContext context)
        {
            foreach (var tree in context.Compilation.SyntaxTrees)
            {
                if (!tree.FilePath.EndsWith(".cs")) continue;
                var root = tree.GetRoot(context.CancellationToken);
                var model = context.Compilation.GetSemanticModel(tree);
                foreach (var declaration in root.DescendantNodes().OfType<StructDeclarationSyntax>())
                {
                    var symbol = model.GetDeclaredSymbol(declaration) as INamedTypeSymbol;
                    if (symbol == null) continue;
                    // Only the param structs (node Params and the instrument's root params),
                    // and only in this package (Dffrnt.AudioKore.*), not the legacy Dffrnt.AudioKoreDsp.
                    var name = symbol.Name;
                    if (name != "Params" && !name.EndsWith("Params")) continue;
                    var ns = symbol.ContainingNamespace?.ToDisplayString() ?? "";
                    if (ns != "Dffrnt.AudioKore" && !ns.StartsWith("Dffrnt.AudioKore.")) continue;
                    var lines = LerpLines(symbol);
                    if (lines.Count == 0) continue;
                    context.AddSource($"{symbol.ToDisplayString()}.Lerp.g.cs",
                        SourceText.From(Emit(symbol, lines), Encoding.UTF8));
                }
            }
        }

        // ------------------------------------------------------------------ model

        // The body lines of the generated Lerp for 'type'; empty when nothing should be generated.
        static List<string> LerpLines(INamedTypeSymbol type)
        {
            // A struct's own Lerp always wins (ModMatrix lerps only the route depths, StepPattern glides).
            if (HasLerp(type)) return new List<string>();

            var fields = type.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(f => f.DeclaredAccessibility == Accessibility.Public && !f.IsStatic)
                .ToList();
            if (fields.Count == 0) return new List<string>();

            // A bool 'bypass' next to a float 'mix' crossfades through BypassMix (the click-free
            // wet/dry the Delay / Reverb / Chorus family uses), not a plain lerp of the mix.
            var hasBypassMix = fields.Any(f => f.Name == "bypass" && IsBool(f.Type))
                && fields.Any(f => f.Name == "mix" && IsFloat(f.Type));

            var lines = new List<string>();
            foreach (var field in fields)
            {
                var line = LineFor(field, hasBypassMix);
                if (line != null) lines.Add(line);
            }
            if (hasBypassMix)
                lines.Add($"t.mix = {BypassMix}.Lerp(a.bypass, a.mix, b.bypass, b.mix, k, out t.bypass);");

            return lines;
        }

        // The body line for one field, or null when the field snaps to 'b'.
        static string LineFor(IFieldSymbol field, bool hasBypassMix)
        {
            var name = field.Name;
            var type = field.Type;

            if (IsFloat(type))
                return hasBypassMix && name == "mix" ? null : $"t.{name} = math.lerp(a.{name}, b.{name}, k);";
            if (IsDouble(type))
                return $"t.{name} = math.lerp(a.{name}, b.{name}, (double)k);";
            if (IsFloatVector(type))
                return $"t.{name} = math.lerp(a.{name}, b.{name}, k);";
            if (field.IsFixedSizeBuffer && type.ToDisplayString() == "float*")
                return $"for (var i = 0; i < {field.FixedSize}; i++) t.{name}[i] = math.lerp(a.{name}[i], b.{name}[i], k);";
            if (type is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Struct && HasUsableLerp(nested))
                return $"t.{name} = {nested.ToDisplayString()}.Lerp(a.{name}, b.{name}, k);";
            return null; // whole choices (bool, enum, integer) and structs without a Lerp snap to 'b'
        }

        // A static Lerp(in T, in T, float) on 'type' — hand-written or from an earlier pass.
        // (Parameters.Length, not Arity: the stripped Roslyn build this compiles against
        // reports Arity as 0 for source methods.)
        static bool HasLerp(INamedTypeSymbol type) =>
            type.GetMembers("Lerp").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic
                && m.Parameters.Length == 3
                && m.Parameters[0].RefKind == RefKind.In
                && m.Parameters[1].RefKind == RefKind.In
                && IsFloat(m.Parameters[2].Type)
                && m.ReturnType.Equals(type, SymbolEqualityComparer.Default));

        // True when 'type' has a Lerp to delegate to: a hand-written one, or a generated one —
        // a param struct (named Params or *Params) that would itself get lines. The generated
        // Lerps are not visible in this pass, so this looks a level deeper than HasLerp.
        static bool HasUsableLerp(INamedTypeSymbol type, HashSet<INamedTypeSymbol> visiting = null)
        {
            if (HasLerp(type)) return true;
            var name = type.Name;
            if (name != "Params" && !name.EndsWith("Params")) return false;
            visiting ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            if (!visiting.Add(type)) return false; // a cycle in the param structs
            var fields = type.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(f => f.DeclaredAccessibility == Accessibility.Public && !f.IsStatic)
                .ToList();
            var usable = false;
            foreach (var field in fields)
            {
                var t = field.Type;
                if (IsFloat(t) || IsDouble(t) || IsFloatVector(t)
                    || (field.IsFixedSizeBuffer && t.ToDisplayString() == "float*"))
                {
                    usable = true;
                    break;
                }
                if (t is INamedTypeSymbol nested && nested.TypeKind == TypeKind.Struct && HasUsableLerp(nested, visiting))
                {
                    usable = true;
                    break;
                }
            }
            visiting.Remove(type);
            return usable;
        }

        // ------------------------------------------------------------------ type checks

        // 'float'. ITypeSymbol.Name is the C# name in a full Roslyn and the CLR name in the
        // stripped build this compiles against, so both are accepted.
        static bool IsFloat(ITypeSymbol type) => type.Name == "float" || type.Name == "Single";

        static bool IsDouble(ITypeSymbol type) => type.Name == "double" || type.Name == "Double";

        static bool IsBool(ITypeSymbol type) => type.Name == "bool" || type.Name == "Boolean";

        // Unity.Mathematics float2 / float3 / float4: math.lerp has an overload for each.
        static bool IsFloatVector(ITypeSymbol type) =>
            type is INamedTypeSymbol n
            && n.TypeKind == TypeKind.Struct
            && n.ContainingNamespace != null
            && n.ContainingNamespace.ToDisplayString() == "Unity.Mathematics"
            && (n.Name == "float2" || n.Name == "float3" || n.Name == "float4");

        // ------------------------------------------------------------------ emission

        static string Emit(INamedTypeSymbol type, List<string> lines)
        {
            var s = new StringBuilder();
            s.AppendLine("// <auto-generated/> Generated by ParamsLerpGenerator. Do not edit.");
            s.AppendLine("using Unity.Mathematics;");
            s.AppendLine();

            var namespaceName = type.ContainingNamespace?.ToDisplayString() ?? "";
            if (namespaceName.Length > 0)
            {
                s.AppendLine($"namespace {namespaceName}");
                s.AppendLine("{");
            }

            // The containing parts, outermost first (SpaceEngine -> Params).
            var parts = new List<INamedTypeSymbol>();
            for (var t = type.ContainingType; t != null; t = t.ContainingType)
                parts.Insert(0, t);
            var indent = "";
            foreach (var containing in parts)
            {
                var kind = containing.TypeKind == TypeKind.Struct ? "struct" : "class";
                s.AppendLine($"{indent}{StructModifiers(containing)}partial {kind} {containing.Name}");
                s.AppendLine($"{indent}{{");
                indent += "    ";
            }

            // Indexing a fixed buffer needs an unsafe context.
            var modifiers = StructModifiers(type);
            if (lines.Any(l => l.StartsWith("for (")) && !modifiers.StartsWith("unsafe"))
                modifiers += "unsafe ";
            s.AppendLine($"{indent}{modifiers}partial struct {type.Name}");
            s.AppendLine($"{indent}{{");
            s.AppendLine($"{indent}    public static {type.Name} Lerp(in {type.Name} a, in {type.Name} b, float k)");
            s.AppendLine($"{indent}    {{");
            s.AppendLine($"{indent}        var t = b;");
            foreach (var line in lines)
                s.AppendLine($"{indent}        {line}");
            s.AppendLine($"{indent}        return t;");
            s.AppendLine($"{indent}    }}");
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
