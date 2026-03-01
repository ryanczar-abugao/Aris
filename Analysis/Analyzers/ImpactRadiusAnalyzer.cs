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
    /// Uses <see cref="SymbolFinder.FindReferencesAsync"/> to compute how many
    /// distinct files reference each publicly visible symbol — its "blast radius".
    /// Only considers symbols declared in the current project's source assembly,
    /// not types pulled in from metadata/NuGet references.
    /// </summary>
    public sealed class ImpactRadiusAnalyzer
        : ICodeAnalyzer<IReadOnlyList<ImpactEntry>>
    {
        public string Name => "Impact / Blast Radius";

        private const int MaxDegreeOfParallelism = 4;

        public async Task<IReadOnlyList<ImpactEntry>> AnalyzeAsync(
            Solution solution, CancellationToken ct, IProgress<string> progress)
        {
            var entries = new ConcurrentBag<ImpactEntry>();

            foreach (var project in solution.Projects)
            {
                ct.ThrowIfCancellationRequested();

                var compilation = await project.GetCompilationAsync(ct);
                if (compilation == null) continue;

                var exposed = GetExposedSymbols(compilation);
                var total = exposed.Count;

                if (total == 0) continue;

                progress.Report(
                    $"Impact: Scanning {total} source symbols in {project.Name}...");

                int processed = 0;
                var semaphore = new SemaphoreSlim(MaxDegreeOfParallelism);

                var tasks = exposed.Select(async symbol =>
                {
                    await semaphore.WaitAsync(ct);
                    try
                    {
                        ct.ThrowIfCancellationRequested();

                        var references = await SymbolFinder.FindReferencesAsync(
                            symbol, solution, ct);

                        var referencingFiles = references
                            .SelectMany(r => r.Locations)
                            .Select(loc => loc.Document.FilePath)
                            .Where(p => p != null)
                            .Distinct()
                            .ToList();

                        entries.Add(new ImpactEntry
                        {
                            SymbolId = symbol.ToDisplayString(
                                SymbolDisplayFormat.FullyQualifiedFormat),
                            SymbolName = symbol.ToDisplayString(
                                SymbolDisplayFormat.MinimallyQualifiedFormat),
                            ReferencedByIds = referencingFiles,
                            BlastRadius = referencingFiles.Count
                        });

                        var current = Interlocked.Increment(ref processed);
                        if (current % 20 == 0 || current == total)
                        {
                            progress.Report(
                                $"Impact: {current}/{total} in {project.Name}");
                        }
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                }).ToList();

                await Task.WhenAll(tasks);
            }

            return entries.ToList();
        }

        private static List<ISymbol> GetExposedSymbols(Compilation compilation)
        {
            var visitor = new ExposedSymbolVisitor(compilation.Assembly);
            visitor.Visit(compilation.GlobalNamespace);
            return visitor.Symbols;
        }

        private sealed class ExposedSymbolVisitor : SymbolVisitor
        {
            private readonly IAssemblySymbol _sourceAssembly;

            public ExposedSymbolVisitor(IAssemblySymbol sourceAssembly)
            {
                _sourceAssembly = sourceAssembly;
            }

            public List<ISymbol> Symbols { get; } = new List<ISymbol>();

            public override void VisitNamespace(INamespaceSymbol symbol)
            {
                foreach (var member in symbol.GetMembers())
                    member.Accept(this);
            }

            public override void VisitNamedType(INamedTypeSymbol symbol)
            {
                // Only analyze symbols declared in the current project's source —
                // skip the entire BCL / NuGet surface that caused the stall.
                if (!symbol.ContainingAssembly.Equals(_sourceAssembly))
                    return;

                if (symbol.DeclaredAccessibility != Accessibility.Public &&
                    symbol.DeclaredAccessibility != Accessibility.Internal)
                    return;

                Symbols.Add(symbol);

                foreach (var member in symbol.GetMembers())
                {
                    if (member is IMethodSymbol m &&
                        m.MethodKind == MethodKind.Ordinary &&
                        (m.DeclaredAccessibility == Accessibility.Public ||
                         m.DeclaredAccessibility == Accessibility.Internal))
                    {
                        Symbols.Add(member);
                    }
                }
            }
        }
    }
}
