using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Dffrnt.AudioKore.Analyzers
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public class DspNodeParamsAnalyzer : DiagnosticAnalyzer
    {
        public const string Ak0001 = "AK0001";
        public const string Ak0002 = "AK0002";
        public const string Ak0007 = "AK0007";

        public static readonly DiagnosticDescriptor NodeWithoutParams = new(
            Ak0001,
            "DSP node without a Params struct",
            "Type '{0}' implements IDspNode but has no nested struct named 'Params'.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor ParamsWithoutNode = new(
            Ak0002,
            "Struct with a Params field is not marked as a DSP node",
            "Type '{0}' has a nested 'struct Params' and a 'public Params p' field but does not implement IDspNode.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor ParamWithoutTelemetry = new(
            Ak0007,
            "Param field marked [Telemetry] without a telemetry slot",
            "Field '{0}' of '{1}' is marked [Telemetry] but '{2}' has no field of that name.",
            "DspNode",
            DiagnosticSeverity.Warning,
            isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(NodeWithoutParams, ParamsWithoutNode, ParamWithoutTelemetry);

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.RegisterSyntaxNodeAction(CheckStruct, SyntaxKind.StructDeclaration);
        }

        private static void CheckStruct(SyntaxNodeAnalysisContext ctx)
        {
            var declaration = (StructDeclarationSyntax)ctx.Node;
            if (declaration.Modifiers.Any(x => x.IsKind(SyntaxKind.AbstractKeyword)))
                return;

            var symbol = ctx.SemanticModel.GetDeclaredSymbol(declaration);
            if (symbol == null)
                return;

            var parameters = symbol.TypeArguments;
            var hasNodeMarker = AllImplementedInterfaces(symbol)
                .Any(i => i is INamedTypeSymbol { Name: "IDspNode" });
            var hasNestedParams = symbol.GetMembers("Params")
                .OfType<INamedTypeSymbol>()
                .Any(t => t.TypeKind == TypeKind.Struct);
            var hasParamsField = symbol.GetMembers("p")
                .OfType<IFieldSymbol>()
                .Any(f => f.DeclaredAccessibility == Accessibility.Public && FQN(f.Type) == FQN(symbol) + ".Params");

            if (hasNodeMarker && !hasNestedParams)
            {
                var message = parameters.Length == 1
                    ? symbol.Name + "." + parameters[0].Name
                    : symbol.ToString();
                ctx.ReportDiagnostic(Diagnostic.Create(NodeWithoutParams, declaration.Identifier.GetLocation(), message));
            }
            else if (!hasNodeMarker && hasNestedParams && hasParamsField)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(ParamsWithoutNode, declaration.Identifier.GetLocation(), symbol.Name));
            }

            // The [Telemetry] pairing: every params field marked [Telemetry] needs a same-named
            // field in the sibling Telemetry struct — the same-name pairing the live resolver
            // (the generated TryLive) walks. Independent of the node checks above, so it also
            // fires on a struct whose node/Params shape is broken the other way.
            var nestedParams = symbol.GetMembers("Params")
                .OfType<INamedTypeSymbol>()
                .FirstOrDefault(t => t.TypeKind == TypeKind.Struct);
            if (nestedParams != null)
            {
                var nestedTelemetry = symbol.GetMembers("Telemetry")
                    .OfType<INamedTypeSymbol>()
                    .FirstOrDefault(t => t.TypeKind == TypeKind.Struct);
                CheckTelemetryFields(ctx, symbol.Name + ".Params", nestedParams,
                    symbol.Name + ".Telemetry", nestedTelemetry);
            }
        }

        // Walks a params struct against its telemetry struct, pairing by name. A field marked
        // [Telemetry] without a same-named telemetry field is a diagnostic — including when the
        // Telemetry struct itself is missing (no field of that name exists there). A nested
        // params struct recurses against its same-named telemetry struct; a node's own Params
        // field (type named 'Params') is skipped here, as that node's pairing is checked at its
        // own declaration, one level down.
        private static void CheckTelemetryFields(SyntaxNodeAnalysisContext ctx, string paramsPath,
            INamedTypeSymbol paramsStruct, string telemetryPath, INamedTypeSymbol telemetryStruct)
        {
            foreach (var field in paramsStruct.GetMembers().OfType<IFieldSymbol>().Where(f => !f.IsStatic))
            {
                if (WantsTelemetry(field) && !HasField(telemetryStruct, field.Name))
                    ctx.ReportDiagnostic(Diagnostic.Create(ParamWithoutTelemetry, field.Locations[0],
                        field.Name, paramsPath, telemetryPath));

                if (telemetryStruct == null
                    || !(field.Type is INamedTypeSymbol nested)
                    || nested.TypeKind != TypeKind.Struct
                    || nested.Name == "Params")
                    continue;
                var slot = telemetryStruct.GetMembers(field.Name)
                    .OfType<IFieldSymbol>()
                    .FirstOrDefault(s => s.Type is INamedTypeSymbol { TypeKind: TypeKind.Struct });
                if (slot == null)
                    continue;
                CheckTelemetryFields(ctx, paramsPath + "." + nested.Name, nested,
                    telemetryPath + "." + field.Name, (INamedTypeSymbol)slot.Type);
            }
        }

        // True when the field carries a [Telemetry] attribute.
        private static bool WantsTelemetry(IFieldSymbol field) =>
            field.GetAttributes().Any(a => a.AttributeClass?.Name == "TelemetryAttribute");

        // True when 'type' (the telemetry struct, possibly absent) declares a non-static field 'name'.
        private static bool HasField(INamedTypeSymbol type, string name) =>
            type != null && type.GetMembers(name).OfType<IFieldSymbol>().Any(f => !f.IsStatic);

        private static IEnumerable<ITypeSymbol> AllImplementedInterfaces(ITypeSymbol type)
        {
            var stack = new Stack<ITypeSymbol>();
            stack.Push(type);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                foreach (var i in current.Interfaces)
                {
                    yield return i;
                    stack.Push(i);
                }
            }
        }

        private static string FQN(ITypeSymbol type)
        {
            var name = type.Name;
            while (type.ContainingType != null)
            {
                name = type.ContainingType.Name + "." + name;
                type = type.ContainingType;
            }
            var ns = type.ContainingNamespace;
            if (ns != null && !ns.IsGlobalNamespace)
                name = ns.ToString() + "." + name;
            return name;
        }
    }
}
