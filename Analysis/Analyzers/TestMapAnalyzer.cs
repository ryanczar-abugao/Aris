using Aris.Analysis.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aris.Analysis.Analyzers
{
    /// <summary>
    /// Maps test methods to their production-code targets using naming
    /// convention analysis and test-framework attribute inspection.
    /// </summary>
    public sealed class TestMapAnalyzer
        : ICodeAnalyzer<IReadOnlyList<TestMapEntry>>
    {
        public string Name => "Test-to-Code Mapping";

        public async Task<IReadOnlyList<TestMapEntry>> AnalyzeAsync(
            Solution solution, CancellationToken ct, IProgress<string> progress)
        {
            var productionTypes = new Dictionary<string, string>();
            var productionMethods = new Dictionary<string, List<string>>();
            var testMethods = new List<TestCandidate>();

            // ── Phase 1: collect production symbols + test methods ─────
            progress.Report("Test Map: Scanning symbols...");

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

                    foreach (var typeDecl in root.DescendantNodes()
                                                 .OfType<TypeDeclarationSyntax>())
                    {
                        var typeSymbol = model.GetDeclaredSymbol(typeDecl, ct)
                            as INamedTypeSymbol;
                        if (typeSymbol == null) continue;

                        bool isTestClass = IsTestClass(typeSymbol);

                        if (!isTestClass)
                        {
                            productionTypes[typeSymbol.Name] = FullId(typeSymbol);

                            foreach (var member in typeSymbol.GetMembers()
                                         .OfType<IMethodSymbol>())
                            {
                                if (member.MethodKind != MethodKind.Ordinary)
                                    continue;

                                if (!productionMethods.ContainsKey(member.Name))
                                    productionMethods[member.Name] = new List<string>();
                                productionMethods[member.Name].Add(FullId(member));
                            }
                        }
                        else
                        {
                            foreach (var method in typeDecl.Members
                                         .OfType<MethodDeclarationSyntax>())
                            {
                                var methodSymbol = model.GetDeclaredSymbol(method, ct)
                                    as IMethodSymbol;
                                if (methodSymbol == null) continue;

                                if (IsTestMethod(methodSymbol))
                                {
                                    testMethods.Add(new TestCandidate
                                    {
                                        TestId = FullId(methodSymbol),
                                        MethodName = methodSymbol.Name,
                                        ClassName = typeSymbol.Name
                                    });
                                }
                            }
                        }
                    }
                }
            }

            // ── Phase 2: match tests → production targets ─────────────
            progress.Report(
                $"Test Map: Matching {testMethods.Count} tests...");

            var entries = new List<TestMapEntry>();

            foreach (var test in testMethods)
            {
                ct.ThrowIfCancellationRequested();

                var targetClass = StripTestAffixes(test.ClassName);
                if (targetClass == null ||
                    !productionTypes.TryGetValue(targetClass, out var targetTypeId))
                    continue;

                var targetMethodName = ExtractTargetMethodName(test.MethodName);
                if (targetMethodName != null &&
                    productionMethods.TryGetValue(targetMethodName, out var methodIds))
                {
                    foreach (var mid in methodIds)
                    {
                        entries.Add(new TestMapEntry
                        {
                            TestNodeId = test.TestId,
                            TargetNodeId = mid,
                            CoverageType = "unit"
                        });
                    }
                }
                else
                {
                    entries.Add(new TestMapEntry
                    {
                        TestNodeId = test.TestId,
                        TargetNodeId = targetTypeId,
                        CoverageType = "class_level"
                    });
                }
            }

            progress.Report($"Test Map: {entries.Count} mappings found.");
            return entries;
        }

        // ── helpers ───────────────────────────────────────────────────

        private static bool IsTestClass(INamedTypeSymbol type) =>
            type.GetAttributes().Any(a =>
                a.AttributeClass?.Name == "TestClassAttribute" ||
                a.AttributeClass?.Name == "TestFixtureAttribute") ||
            type.GetMembers().OfType<IMethodSymbol>().Any(IsTestMethod);

        private static bool IsTestMethod(IMethodSymbol method) =>
            method.GetAttributes().Any(a =>
                a.AttributeClass?.Name == "TestMethodAttribute" ||
                a.AttributeClass?.Name == "FactAttribute" ||
                a.AttributeClass?.Name == "TheoryAttribute" ||
                a.AttributeClass?.Name == "TestAttribute");

        private static string StripTestAffixes(string name)
        {
            if (name.EndsWith("Tests", StringComparison.Ordinal))
                return name.Substring(0, name.Length - 5);
            if (name.EndsWith("Test", StringComparison.Ordinal))
                return name.Substring(0, name.Length - 4);
            if (name.StartsWith("Test", StringComparison.Ordinal) && name.Length > 4)
                return name.Substring(4);
            return null;
        }

        private static string ExtractTargetMethodName(string testMethodName)
        {
            var parts = testMethodName.Split('_');
            var candidate = parts[0];
            if (candidate.StartsWith("Test", StringComparison.Ordinal) &&
                candidate.Length > 4)
                candidate = candidate.Substring(4);

            if (candidate.EndsWith("Should", StringComparison.Ordinal))
                candidate = candidate.Substring(0, candidate.Length - 6);

            return candidate.Length > 0 ? candidate : null;
        }

        private static string FullId(ISymbol symbol) =>
            symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        private struct TestCandidate
        {
            public string TestId;
            public string MethodName;
            public string ClassName;
        }
    }
}
