using Aris.Analysis.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Aris.Analysis.Analyzers
{
    /// <summary>
    /// Builds a graph of types, methods, inheritance, containment,
    /// returns, consumes, and validates relationships.
    /// Each node carries an XML-doc or auto-generated summary and a complexity score.
    /// </summary>
    public sealed class StructuralGraphAnalyzer : ICodeAnalyzer<StructuralGraph>
    {
        public string Name => "Structural Graph";

        public async Task<StructuralGraph> AnalyzeAsync(
            Solution solution, CancellationToken ct, IProgress<string> progress)
        {
            var nodes = new List<SymbolNode>();
            var edges = new List<SymbolEdge>();

            foreach (var project in solution.Projects)
            {
                ct.ThrowIfCancellationRequested();

                var compilation = await project.GetCompilationAsync(ct);
                if (compilation == null) continue;

                foreach (var tree in compilation.SyntaxTrees)
                {
                    ct.ThrowIfCancellationRequested();

                    var model = compilation.GetSemanticModel(tree);
                    var root = await tree.GetRootAsync(ct);
                    WalkSymbols(model, root, nodes, edges, ct);
                }
            }

            return new StructuralGraph { Nodes = nodes, Edges = edges };
        }

        private static void WalkSymbols(
            SemanticModel model,
            SyntaxNode root,
            List<SymbolNode> nodes,
            List<SymbolEdge> edges,
            CancellationToken ct)
        {
            foreach (var node in root.DescendantNodes())
            {
                ct.ThrowIfCancellationRequested();

                var symbol = model.GetDeclaredSymbol(node);
                if (symbol == null) continue;

                if (symbol is INamedTypeSymbol typeSymbol)
                {
                    nodes.Add(ToNode(typeSymbol, node));

                    if (typeSymbol.BaseType != null &&
                        typeSymbol.BaseType.SpecialType == SpecialType.None)
                    {
                        edges.Add(new SymbolEdge
                        {
                            SourceId = FullId(typeSymbol),
                            TargetId = FullId(typeSymbol.BaseType),
                            Relation = "Inherits"
                        });
                    }

                    foreach (var iface in typeSymbol.Interfaces)
                    {
                        edges.Add(new SymbolEdge
                        {
                            SourceId = FullId(typeSymbol),
                            TargetId = FullId(iface),
                            Relation = "Implements"
                        });
                    }

                    // ── Consumes: DI constructor parameters ────────────
                    foreach (var consumed in GetConsumedServices(typeSymbol))
                    {
                        edges.Add(new SymbolEdge
                        {
                            SourceId = FullId(typeSymbol),
                            TargetId = FullId(consumed),
                            Relation = "Consumes"
                        });
                    }

                    // ── Validates: validator → DTO ─────────────────────
                    var validatedType = GetValidatedType(typeSymbol);
                    if (validatedType != null)
                    {
                        edges.Add(new SymbolEdge
                        {
                            SourceId = FullId(typeSymbol),
                            TargetId = FullId(validatedType),
                            Relation = "Validates"
                        });
                    }
                }
                else if (symbol is IMethodSymbol methodSymbol &&
                         methodSymbol.MethodKind == MethodKind.Ordinary)
                {
                    nodes.Add(ToNode(methodSymbol, node));

                    if (methodSymbol.ContainingType != null)
                    {
                        edges.Add(new SymbolEdge
                        {
                            SourceId = FullId(methodSymbol.ContainingType),
                            TargetId = FullId(methodSymbol),
                            Relation = "Contains"
                        });
                    }

                    // ── Returns: method → return type ─────────────────
                    var returnTarget = UnwrapReturnType(methodSymbol.ReturnType);
                    if (returnTarget != null &&
                        returnTarget.SpecialType == SpecialType.None)
                    {
                        edges.Add(new SymbolEdge
                        {
                            SourceId = FullId(methodSymbol),
                            TargetId = FullId(returnTarget),
                            Relation = "Returns"
                        });
                    }
                }
                else if (symbol is IPropertySymbol propertySymbol)
                {
                    nodes.Add(ToNode(propertySymbol, node));

                    if (propertySymbol.ContainingType != null)
                    {
                        edges.Add(new SymbolEdge
                        {
                            SourceId = FullId(propertySymbol.ContainingType),
                            TargetId = FullId(propertySymbol),
                            Relation = "Contains"
                        });
                    }
                }
            }
        }

        // ── node builder ──────────────────────────────────────────────

        private static SymbolNode ToNode(ISymbol symbol, SyntaxNode syntaxNode)
        {
            var location = symbol.Locations.Length > 0 ? symbol.Locations[0] : null;
            var lineSpan = location?.GetMappedLineSpan();

            return new SymbolNode
            {
                Id = FullId(symbol),
                Name = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                Kind = symbol.Kind.ToString(),
                FilePath = lineSpan?.Path,
                LineNumber = lineSpan?.StartLinePosition.Line + 1 ?? 0,
                Summary = ExtractSummary(symbol),
                Complexity = ComputeNodeComplexity(symbol, syntaxNode)
            };
        }

        // ── XML-doc / auto-summary ────────────────────────────────────

        private static string ExtractSummary(ISymbol symbol)
        {
            var xml = symbol.GetDocumentationCommentXml();
            if (!string.IsNullOrEmpty(xml))
            {
                try
                {
                    var doc = XDocument.Parse(xml);
                    var summary = doc.Descendants("summary").FirstOrDefault();
                    if (summary != null)
                    {
                        var text = string.Join(" ",
                            summary.Value.Split(
                                new[] { '\r', '\n', ' ' },
                                StringSplitOptions.RemoveEmptyEntries));
                        if (!string.IsNullOrEmpty(text)) return text;
                    }
                }
                catch { }
            }

            return GenerateAutoSummary(symbol);
        }

        private static string GenerateAutoSummary(ISymbol symbol)
        {
            if (symbol is IMethodSymbol m)
            {
                var ret = m.ReturnsVoid
                    ? "void"
                    : m.ReturnType.ToDisplayString(
                        SymbolDisplayFormat.MinimallyQualifiedFormat);
                var parms = string.Join(", ",
                    m.Parameters.Select(p =>
                        p.Type.ToDisplayString(
                            SymbolDisplayFormat.MinimallyQualifiedFormat)));
                return $"({parms}) \u2192 {ret}";
            }

            if (symbol is INamedTypeSymbol t)
            {
                var kind = t.TypeKind.ToString().ToLowerInvariant();
                var count = t.GetMembers().Count(mem => !mem.IsImplicitlyDeclared);
                return $"{kind} with {count} members";
            }

            if (symbol is IPropertySymbol prop)
            {
                return $"{prop.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} property";
            }

            return null;
        }

        // ── complexity ────────────────────────────────────────────────

        private static int ComputeNodeComplexity(ISymbol symbol, SyntaxNode syntaxNode)
        {
            if (symbol is IMethodSymbol && syntaxNode is MethodDeclarationSyntax method)
                return ComputeCyclomaticComplexity(method);

            if (symbol is INamedTypeSymbol type)
                return type.GetMembers().Count(m => !m.IsImplicitlyDeclared);

            return 0;
        }

        private static int ComputeCyclomaticComplexity(MethodDeclarationSyntax method)
        {
            if (method.Body == null) return 1;

            int cc = 1;
            foreach (var n in method.Body.DescendantNodes())
            {
                switch (n.Kind())
                {
                    case SyntaxKind.IfStatement:
                    case SyntaxKind.WhileStatement:
                    case SyntaxKind.ForStatement:
                    case SyntaxKind.ForEachStatement:
                    case SyntaxKind.CaseSwitchLabel:
                    case SyntaxKind.CatchClause:
                    case SyntaxKind.ConditionalExpression:
                    case SyntaxKind.CoalesceExpression:
                    case SyntaxKind.LogicalAndExpression:
                    case SyntaxKind.LogicalOrExpression:
                        cc++;
                        break;
                }
            }
            return cc;
        }

        // ── semantic edge helpers ─────────────────────────────────────

        private static INamedTypeSymbol UnwrapReturnType(ITypeSymbol returnType)
        {
            if (returnType is INamedTypeSymbol named)
            {
                if ((named.Name == "Task" || named.Name == "ValueTask") &&
                    named.TypeArguments.Length == 1)
                {
                    return named.TypeArguments[0] as INamedTypeSymbol;
                }

                if (named.SpecialType == SpecialType.None)
                    return named;
            }

            return null;
        }

        private static IEnumerable<INamedTypeSymbol> GetConsumedServices(
            INamedTypeSymbol type)
        {
            foreach (var ctor in type.Constructors)
            {
                foreach (var param in ctor.Parameters)
                {
                    if (param.Type is INamedTypeSymbol paramType &&
                        (paramType.TypeKind == TypeKind.Interface ||
                         paramType.IsAbstract) &&
                        paramType.SpecialType == SpecialType.None)
                    {
                        yield return paramType;
                    }
                }
            }
        }

        private static INamedTypeSymbol GetValidatedType(INamedTypeSymbol type)
        {
            if (!type.Name.EndsWith("Validator", StringComparison.Ordinal))
                return null;

            var baseType = type.BaseType;
            while (baseType != null)
            {
                if (baseType.IsGenericType &&
                    baseType.Name.Contains("Validator") &&
                    baseType.TypeArguments.Length == 1)
                {
                    return baseType.TypeArguments[0] as INamedTypeSymbol;
                }

                baseType = baseType.BaseType;
            }

            return null;
        }

        private static string FullId(ISymbol symbol) =>
            symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }
}
