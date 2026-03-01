using Aris.Analysis.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aris.Analysis.Analyzers
{
    /// <summary>
    /// Builds an intra-solution call graph, performs BFS reachability from
    /// detected entry points, then runs control-flow / data-flow analysis
    /// only on methods that are actually reachable.  Methods outside the
    /// solution source or unreachable from any entry point are excluded.
    /// </summary>
    public sealed class ExecutionFlowAnalyzer
        : ICodeAnalyzer<IReadOnlyList<ExecutionFlowEntry>>
    {
        public string Name => "Execution Flow";

        public async Task<IReadOnlyList<ExecutionFlowEntry>> AnalyzeAsync(
            Solution solution, CancellationToken ct, IProgress<string> progress)
        {
            var methods = new Dictionary<string, MethodRecord>();
            var callGraph = new Dictionary<string, List<string>>();

            // ── Phase 1: collect every source method + its callees ─────
            progress.Report("Execution Flow: Building call graph...");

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

                    foreach (var method in root.DescendantNodes()
                                               .OfType<MethodDeclarationSyntax>())
                    {
                        if (method.Body == null && method.ExpressionBody == null)
                            continue;

                        var symbol = model.GetDeclaredSymbol(method, ct);
                        if (symbol == null) continue;

                        var id = FullId(symbol);
                        methods[id] = new MethodRecord
                        {
                            Symbol = symbol,
                            Syntax = method,
                            Model = model
                        };

                        callGraph[id] = CollectCallees(model, method, ct);
                    }
                }
            }

            // ── Phase 2: entry-point detection + BFS reachability ─────
            progress.Report(
                $"Execution Flow: {methods.Count} methods found. Computing reachability...");

            var entryPoints = new HashSet<string>();
            foreach (var kvp in methods)
            {
                if (IsEntryPoint(kvp.Value.Symbol))
                    entryPoints.Add(kvp.Key);
            }

            var reachable = ComputeReachable(entryPoints, callGraph, methods);

            progress.Report(
                $"Execution Flow: {reachable.Count}/{methods.Count} methods reachable " +
                $"from {entryPoints.Count} entry points");

            // ── Phase 3: analyze reachable methods only ───────────────
            var entries = new List<ExecutionFlowEntry>();

            foreach (var id in reachable)
            {
                ct.ThrowIfCancellationRequested();

                if (!methods.TryGetValue(id, out var record)) continue;

                var entry = AnalyzeMethod(record.Model, record.Syntax, record.Symbol);
                if (entry == null) continue;

                entry.IsEntryPoint = entryPoints.Contains(id);
                entry.Callees = callGraph.TryGetValue(id, out var c)
                    ? c.Where(cid => methods.ContainsKey(cid)).Distinct().ToList()
                    : new List<string>();

                ExtractRouteMetadata(record.Symbol, entry);

                entries.Add(entry);
            }

            return entries;
        }

        // ── call-graph helpers ────────────────────────────────────────

        private static List<string> CollectCallees(
            SemanticModel model,
            MethodDeclarationSyntax method,
            CancellationToken ct)
        {
            var callees = new List<string>();
            SyntaxNode body = (SyntaxNode)method.Body ?? method.ExpressionBody;
            if (body == null) return callees;

            foreach (var invocation in body.DescendantNodes()
                                           .OfType<InvocationExpressionSyntax>())
            {
                var info = model.GetSymbolInfo(invocation, ct);
                if (info.Symbol is IMethodSymbol calledMethod)
                {
                    callees.Add(FullId(calledMethod.OriginalDefinition));
                }
            }

            return callees;
        }

        private static HashSet<string> ComputeReachable(
            HashSet<string> entryPoints,
            Dictionary<string, List<string>> callGraph,
            Dictionary<string, MethodRecord> methods)
        {
            var reachable = new HashSet<string>();
            var queue = new Queue<string>(entryPoints);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!reachable.Add(current)) continue;

                if (callGraph.TryGetValue(current, out var callees))
                {
                    foreach (var callee in callees)
                    {
                        if (!reachable.Contains(callee) && methods.ContainsKey(callee))
                            queue.Enqueue(callee);
                    }
                }
            }

            return reachable;
        }

        private static bool IsEntryPoint(IMethodSymbol method)
        {
            if (method.Name == "Main" && method.IsStatic)
                return true;

            if (method.GetAttributes().Any(a =>
                a.AttributeClass?.Name == "TestMethodAttribute" ||
                a.AttributeClass?.Name == "FactAttribute" ||
                a.AttributeClass?.Name == "TheoryAttribute" ||
                a.AttributeClass?.Name == "TestAttribute"))
                return true;

            if (method.DeclaredAccessibility == Accessibility.Public &&
                method.ContainingType?.DeclaredAccessibility == Accessibility.Public)
                return true;

            return false;
        }

        // ── per-method analysis ───────────────────────────────────────

        private static ExecutionFlowEntry AnalyzeMethod(
            SemanticModel model,
            MethodDeclarationSyntax method,
            IMethodSymbol symbol)
        {
            var entry = new ExecutionFlowEntry
            {
                MethodId = FullId(symbol),
                MethodName = symbol.ToDisplayString(
                    SymbolDisplayFormat.MinimallyQualifiedFormat),
                DataFlowIn = new List<string>(),
                DataFlowOut = new List<string>()
            };

            if (method.Body != null)
            {
                var controlFlow = model.AnalyzeControlFlow(method.Body);
                if (controlFlow.Succeeded)
                {
                    entry.HasUnreachableCode =
                        !controlFlow.EndPointIsReachable &&
                        method.Body.Statements.Count > 0;
                }

                var dataFlow = model.AnalyzeDataFlow(method.Body);
                if (dataFlow.Succeeded)
                {
                    entry.DataFlowIn = dataFlow.DataFlowsIn
                        .Select(s => s.Name).ToList();
                    entry.DataFlowOut = dataFlow.DataFlowsOut
                        .Select(s => s.Name).ToList();
                }

                entry.CyclomaticComplexity = ComputeCyclomaticComplexity(method);
            }
            else
            {
                // Expression-bodied: single path, no block-level flow.
                entry.CyclomaticComplexity = 1;
            }

            return entry;
        }

        private static int ComputeCyclomaticComplexity(MethodDeclarationSyntax method)
        {
            int complexity = 1;

            foreach (var node in method.DescendantNodes())
            {
                switch (node.Kind())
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
                        complexity++;
                        break;
                }
            }

            return complexity;
        }

        // ── route / business-label extraction ─────────────────────

        private static readonly HashSet<string> HttpVerbs = new HashSet<string>
        {
            "HttpGetAttribute", "HttpPostAttribute", "HttpPutAttribute",
            "HttpDeleteAttribute", "HttpPatchAttribute"
        };

        private static void ExtractRouteMetadata(
            IMethodSymbol symbol, ExecutionFlowEntry entry)
        {
            string verb = null;
            string template = null;

            foreach (var attr in symbol.GetAttributes())
            {
                var attrName = attr.AttributeClass?.Name;
                if (attrName == null) continue;

                if (HttpVerbs.Contains(attrName))
                {
                    verb = attrName.Replace("Http", "")
                                   .Replace("Attribute", "")
                                   .ToUpperInvariant();
                    if (attr.ConstructorArguments.Length > 0)
                        template = attr.ConstructorArguments[0].Value as string;
                }
                else if (attrName == "RouteAttribute" && template == null)
                {
                    if (attr.ConstructorArguments.Length > 0)
                        template = attr.ConstructorArguments[0].Value as string;
                }
            }

            if (verb != null || template != null)
            {
                var classRoute = ExtractClassRoute(symbol.ContainingType);
                var fullRoute = CombineRoutes(classRoute, template);

                entry.EntryPointUrl = verb != null
                    ? $"{verb} {fullRoute}"
                    : fullRoute;
            }

            entry.BusinessLabel = DeriveBusinessLabel(symbol, verb);
        }

        private static string ExtractClassRoute(INamedTypeSymbol type)
        {
            if (type == null) return null;

            foreach (var attr in type.GetAttributes())
            {
                if (attr.AttributeClass?.Name == "RouteAttribute" &&
                    attr.ConstructorArguments.Length > 0)
                {
                    var t = attr.ConstructorArguments[0].Value as string;
                    if (t != null)
                        return t.Replace("[controller]",
                            type.Name.Replace("Controller", ""));
                }
            }

            return null;
        }

        private static string CombineRoutes(string classRoute, string methodRoute)
        {
            if (classRoute == null) return methodRoute ?? "";
            if (methodRoute == null) return classRoute;
            return classRoute.TrimEnd('/') + "/" + methodRoute.TrimStart('/');
        }

        private static string DeriveBusinessLabel(IMethodSymbol symbol, string verb)
        {
            if (verb != null)
            {
                var controller = symbol.ContainingType?.Name
                    .Replace("Controller", "") ?? "";
                return $"{controller}.{symbol.Name}";
            }

            var containing = symbol.ContainingType?.Name ?? "";
            if (containing.EndsWith("Service") || containing.EndsWith("Handler") ||
                containing.EndsWith("Manager") || containing.EndsWith("Repository"))
            {
                return $"{containing}.{symbol.Name}";
            }

            return null;
        }

        private static string FullId(ISymbol symbol) =>
            symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        private struct MethodRecord
        {
            public IMethodSymbol Symbol;
            public MethodDeclarationSyntax Syntax;
            public SemanticModel Model;
        }
    }
}
