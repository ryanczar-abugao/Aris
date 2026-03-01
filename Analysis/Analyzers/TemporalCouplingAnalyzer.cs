using Aris.Analysis.Models;
using LibGit2Sharp;
using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aris.Analysis.Analyzers
{
    /// <summary>
    /// Cross-references the Git commit log (via LibGit2Sharp) to find files
    /// that frequently change together — an indicator of temporal coupling.
    /// </summary>
    public sealed class TemporalCouplingAnalyzer
        : ICodeAnalyzer<IReadOnlyList<TemporalCouplingEntry>>
    {
        public string Name => "Temporal Coupling";

        private const int MaxCommits = 500;
        private const int ProgressInterval = 50;
        private const double MinCouplingStrength = 0.3;

        public Task<IReadOnlyList<TemporalCouplingEntry>> AnalyzeAsync(
            Solution solution, CancellationToken ct, IProgress<string> progress)
        {
            var entries = new List<TemporalCouplingEntry>();

            var solutionDir = Path.GetDirectoryName(solution.FilePath);
            if (solutionDir == null)
                return Task.FromResult<IReadOnlyList<TemporalCouplingEntry>>(entries);

            string repoPath;
            try
            {
                repoPath = Repository.Discover(solutionDir);
            }
            catch (Exception ex)
            {
                progress.Report($"Temporal Coupling: Git discovery failed ({ex.Message}). Skipping.");
                return Task.FromResult<IReadOnlyList<TemporalCouplingEntry>>(entries);
            }

            if (repoPath == null)
            {
                progress.Report("Temporal Coupling: No Git repository found. Skipping.");
                return Task.FromResult<IReadOnlyList<TemporalCouplingEntry>>(entries);
            }

            try
            {
                using (var repo = new Repository(repoPath))
                {
                    var coChangeMatrix = new Dictionary<string, Dictionary<string, int>>();
                    var fileChangeCount = new Dictionary<string, int>();
                    int commitCount = 0;

                    foreach (var commit in repo.Commits.Take(MaxCommits))
                    {
                        ct.ThrowIfCancellationRequested();

                        if (!commit.Parents.Any()) continue;
                        var parent = commit.Parents.First();
                        var diff = repo.Diff.Compare<TreeChanges>(parent.Tree, commit.Tree);

                        var changedFiles = diff
                            .Where(d => d.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                            .Select(d => d.Path)
                            .ToList();

                        foreach (var file in changedFiles)
                        {
                            if (!fileChangeCount.ContainsKey(file))
                                fileChangeCount[file] = 0;
                            fileChangeCount[file]++;

                            if (!coChangeMatrix.ContainsKey(file))
                                coChangeMatrix[file] = new Dictionary<string, int>();

                            foreach (var other in changedFiles)
                            {
                                if (file == other) continue;

                                if (!coChangeMatrix[file].ContainsKey(other))
                                    coChangeMatrix[file][other] = 0;
                                coChangeMatrix[file][other]++;
                            }
                        }

                        commitCount++;
                        if (commitCount % ProgressInterval == 0)
                        {
                            progress.Report(
                                $"Temporal Coupling: {commitCount} commits scanned...");
                        }
                    }

                    progress.Report(
                        $"Temporal Coupling: {commitCount} commits done. Building matrix...");

                    var seen = new HashSet<string>();

                    foreach (var kvp in coChangeMatrix)
                    {
                        foreach (var inner in kvp.Value)
                        {
                            var key = string.Compare(kvp.Key, inner.Key, StringComparison.Ordinal) < 0
                                ? $"{kvp.Key}|{inner.Key}"
                                : $"{inner.Key}|{kvp.Key}";

                            if (seen.Contains(key)) continue;
                            seen.Add(key);

                            int countA;
                            if (!fileChangeCount.TryGetValue(kvp.Key, out countA) || countA == 0)
                                countA = 1;

                            int countB;
                            if (!fileChangeCount.TryGetValue(inner.Key, out countB) || countB == 0)
                                countB = 1;

                            var maxChanges = Math.Max(countA, countB);
                            var strength = (double)inner.Value / maxChanges;

                            if (strength >= MinCouplingStrength)
                            {
                                entries.Add(new TemporalCouplingEntry
                                {
                                    FileA = kvp.Key,
                                    FileB = inner.Key,
                                    CoChangeCount = inner.Value,
                                    CouplingStrength = Math.Round(strength, 3)
                                });
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                progress.Report($"Temporal Coupling: Error reading repository ({ex.Message}). Skipping.");
                return Task.FromResult<IReadOnlyList<TemporalCouplingEntry>>(entries);
            }

            return Task.FromResult<IReadOnlyList<TemporalCouplingEntry>>(entries);
        }
    }
}
