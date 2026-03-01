using Aris.Analysis.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aris.Analysis.Analyzers
{
    /// <summary>
    /// Detects unreferenced private members and unused internal types by
    /// counting references across the entire solution via
    /// <see cref="SymbolFinder.FindReferencesAsync"/>.
    /// Only considers symbols declared in the current project's source assembly.
    /// </summary>
    public sealed class DeadCodeAnalyzer
        : ICodeAnalyzer<IReadOnlyList<DeadCodeEntry>>
    {
        public string Name => "Dead Code Detection";

        private const int MaxDegreeOfParallelism = 4;

        public async Task<IReadOnlyList<DeadCodeEntry>> AnalyzeAsync(
            Solution solution, CancellationToken ct, IProgress<string> progress)
        {
            var deadCode = new ConcurrentBag<DeadCodeEntry>();

            foreach (var project in solution.Projects)
            {
                ct.ThrowIfCancellationRequested();

                var compilation = await project.GetCompilationAsync(ct);
                if (compilation == null) continue;

                var candidates = GetAnalyzableSymbols(compilation);
                var total = candidates.Count;

                if (total == 0) continue;

                progress.Report(
                    $"Dead Code: Scanning {total} source symbols in {project.Name}...");

                int processed = 0;
                var semaphore = new SemaphoreSlim(MaxDegreeOfParallelism);

                var tasks = candidates.Select(async symbol =>
                {
                    await semaphore.WaitAsync(ct);
                    try
                    {
                        ct.ThrowIfCancellationRequested();

                        if (IsEntryPoint(symbol)) return;

                        var references = await SymbolFinder.FindReferencesAsync(
                            symbol, solution, ct);

                        var refCount = references.Sum(r => r.Locations.Count());

                        if (refCount == 0)
                        {
                            var location = symbol.Locations.FirstOrDefault();
                            var lineSpan = location?.GetMappedLineSpan();

                            deadCode.Add(new DeadCodeEntry
                            {
                                SymbolId = symbol.ToDisplayString(
                                    SymbolDisplayFormat.FullyQualifiedFormat),
                                SymbolName = symbol.ToDisplayString(
                                    SymbolDisplayFormat.MinimallyQualifiedFormat),
                                Kind = symbol.Kind.ToString(),
                                FilePath = lineSpan?.Path,
                                LineNumber = lineSpan?.StartLinePosition.Line + 1 ?? 0,
                                ReferenceCount = 0
                            });
                        }

                        var current = Interlocked.Increment(ref processed);
                        if (current % 20 == 0 || current == total)
                        {
                            progress.Report(
                                $"Dead Code: {current}/{total} in {project.Name}");
                        }
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                }).ToList();

                await Task.WhenAll(tasks);
            }

            return deadCode.ToList();
        }

        private static List<ISymbol> GetAnalyzableSymbols(Compilation compilation)
        {
            var symbols = new List<ISymbol>();
            CollectSymbols(compilation.GlobalNamespace, compilation.Assembly, symbols);
            return symbols;
        }

        private static void CollectSymbols(
            INamespaceSymbol ns, IAssemblySymbol sourceAssembly, List<ISymbol> symbols)
        {
            foreach (var member in ns.GetMembers())
            {
                if (member is INamespaceSymbol childNs)
                {
                    CollectSymbols(childNs, sourceAssembly, symbols);
                }
                else if (member is INamedTypeSymbol type &&
                         !type.IsImplicitlyDeclared &&
                         type.ContainingAssembly.Equals(sourceAssembly))
                {
                    symbols.Add(type);

                    foreach (var typeMember in type.GetMembers())
                    {
                        if (!typeMember.IsImplicitlyDeclared &&
                            typeMember.DeclaredAccessibility == Accessibility.Private)
                        {
                            symbols.Add(typeMember);
                        }
                    }
                }
            }
        }

        private static bool IsEntryPoint(ISymbol symbol)
        {
            if (symbol is IMethodSymbol method)
            {
                if (method.Name == "Main" && method.IsStatic)
                    return true;

                if (method.GetAttributes().Any(a =>
                    a.AttributeClass?.Name == "TestMethodAttribute" ||
                    a.AttributeClass?.Name == "FactAttribute" ||
                    a.AttributeClass?.Name == "TestAttribute"))
                    return true;
            }

            if (symbol is INamedTypeSymbol type)
            {
                if (type.GetAttributes().Any(a =>
                    a.AttributeClass?.Name == "TestClassAttribute" ||
                    a.AttributeClass?.Name == "ApiControllerAttribute"))
                    return true;
            }

            return false;
        }
    }
}
