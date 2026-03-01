using Aris.Analysis.Models;
using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Aris.Analysis
{
    public sealed class ArisOrchestrator
    {
        private readonly ICodeAnalyzer<StructuralGraph> _structural;
        private readonly ICodeAnalyzer<IReadOnlyList<ExecutionFlowEntry>> _flow;
        private readonly ICodeAnalyzer<IReadOnlyList<ImpactEntry>> _impact;
        private readonly ICodeAnalyzer<IReadOnlyList<DeadCodeEntry>> _deadCode;
        private readonly ICodeAnalyzer<IReadOnlyList<TemporalCouplingEntry>> _temporal;
        private readonly ICodeAnalyzer<PackageAnalysisResult> _packages;
        private readonly ICodeAnalyzer<IReadOnlyList<TestMapEntry>> _testMap;

        public ArisOrchestrator(
            ICodeAnalyzer<StructuralGraph> structural,
            ICodeAnalyzer<IReadOnlyList<ExecutionFlowEntry>> flow,
            ICodeAnalyzer<IReadOnlyList<ImpactEntry>> impact,
            ICodeAnalyzer<IReadOnlyList<DeadCodeEntry>> deadCode,
            ICodeAnalyzer<IReadOnlyList<TemporalCouplingEntry>> temporal,
            ICodeAnalyzer<PackageAnalysisResult> packages,
            ICodeAnalyzer<IReadOnlyList<TestMapEntry>> testMap)
        {
            _structural = structural;
            _flow = flow;
            _impact = impact;
            _deadCode = deadCode;
            _temporal = temporal;
            _packages = packages;
            _testMap = testMap;
        }

        public async Task<AnalysisResult> RunAsync(
            Solution solution,
            CancellationToken ct,
            IProgress<string> progress)
        {
            var result = new AnalysisResult
            {
                SolutionName = solution.FilePath != null
                    ? Path.GetFileNameWithoutExtension(solution.FilePath)
                    : "Unknown",
                AnalyzedAt = DateTime.UtcNow
            };

            progress.Report($"[1/7] {_structural.Name}...");
            result.StructuralGraph = await _structural.AnalyzeAsync(solution, ct, progress);
            ct.ThrowIfCancellationRequested();

            progress.Report($"[2/7] {_flow.Name}...");
            result.ExecutionFlows =
                new List<ExecutionFlowEntry>(await _flow.AnalyzeAsync(solution, ct, progress));
            ct.ThrowIfCancellationRequested();

            progress.Report($"[3/7] {_impact.Name}...");
            result.ImpactMap =
                new List<ImpactEntry>(await _impact.AnalyzeAsync(solution, ct, progress));
            ct.ThrowIfCancellationRequested();

            progress.Report($"[4/7] {_deadCode.Name}...");
            result.DeadCode =
                new List<DeadCodeEntry>(await _deadCode.AnalyzeAsync(solution, ct, progress));
            ct.ThrowIfCancellationRequested();

            progress.Report($"[5/7] {_temporal.Name}...");
            result.TemporalCouplings =
                new List<TemporalCouplingEntry>(await _temporal.AnalyzeAsync(solution, ct, progress));
            ct.ThrowIfCancellationRequested();

            progress.Report($"[6/7] {_packages.Name}...");
            var pkgResult = await _packages.AnalyzeAsync(solution, ct, progress);
            result.UnusedLibraries = new List<UnusedLibraryEntry>(pkgResult.Unused);
            result.UsedPackages = new List<UsedPackageEntry>(pkgResult.Used);
            ct.ThrowIfCancellationRequested();

            progress.Report($"[7/7] {_testMap.Name}...");
            result.TestMap =
                new List<TestMapEntry>(await _testMap.AnalyzeAsync(solution, ct, progress));

            return result;
        }
    }
}
