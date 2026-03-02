using Aris.Analysis.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Aris.Export
{
    /// <summary>
    /// Generates two output artefacts:
    ///   • <c>context.json</c>  — Token-Optimized Notation (TOON): indexed arrays,
    ///     deduped file paths, abbreviated keys, self-describing schemas.
    ///   • <c>analysis.md</c> — Mermaid.js-compatible human-readable report.
    /// </summary>
    public sealed class AnalysisExporter
    {
        private static readonly JsonSerializerSettings JsonSettings =
            new JsonSerializerSettings
            {
                ContractResolver = new CamelCasePropertyNamesContractResolver(),
                Formatting = Formatting.None,
                NullValueHandling = NullValueHandling.Ignore
            };

        public Task ExportAsync(
            AnalysisResult result, string outputDir, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            Directory.CreateDirectory(outputDir);

            var toon = BuildToon(result);
            var json = JsonConvert.SerializeObject(toon, JsonSettings);
            File.WriteAllText(
                Path.Combine(outputDir, "context.json"), json, Encoding.UTF8);

            ct.ThrowIfCancellationRequested();

            var markdown = GenerateMarkdown(result);
            File.WriteAllText(
                Path.Combine(outputDir, "analysis.md"), markdown, Encoding.UTF8);

            return Task.CompletedTask;
        }

        // ================================================================
        //  TOON — Token-Optimized Notation for AI ingestion
        // ================================================================

        private static object BuildToon(AnalysisResult r)
        {
            var ctx = new ToonContext();

            // ── nodes (register structural graph first) ────────────────
            var nodes = new List<object[]>();
            if (r.StructuralGraph?.Nodes != null)
            {
                foreach (var n in r.StructuralGraph.Nodes)
                {
                    var idx = ctx.RegisterNode(
                        n.Id, n.Name, n.Kind, n.FilePath, n.LineNumber);
                    nodes.Add(new object[]
                    {
                        idx,
                        n.Name,
                        KindAbbrev(n.Kind),
                        ctx.FileIdx(n.FilePath),
                        n.LineNumber,
                        n.Summary,
                        n.Complexity
                    });
                }
            }

            // ── edges ──────────────────────────────────────────────────
            var edges = new List<object[]>();
            if (r.StructuralGraph?.Edges != null)
            {
                foreach (var e in r.StructuralGraph.Edges)
                {
                    var src = ctx.NodeIdx(e.SourceId);
                    var tgt = ctx.EnsureNode(e.TargetId, e.TargetId, "?");
                    if (src >= 0 && tgt >= 0)
                        edges.Add(new object[] { src, tgt, RelAbbrev(e.Relation) });
                }
            }

            // ── flows ─────────────────────────────────────────────────
            var flows = new List<object[]>();
            if (r.ExecutionFlows != null)
            {
                foreach (var f in r.ExecutionFlows)
                {
                    var ni = ctx.EnsureNode(f.MethodId, f.MethodName, "Method");
                    var calleeIdxs = f.Callees
                        .Select(c => ctx.NodeIdx(c))
                        .Where(i => i >= 0)
                        .Distinct()
                        .ToArray();

                    flows.Add(new object[]
                    {
                        ni,
                        f.CyclomaticComplexity,
                        f.HasUnreachableCode ? 1 : 0,
                        f.DataFlowIn.Count > 0 ? (object)f.DataFlowIn : null,
                        f.DataFlowOut.Count > 0 ? (object)f.DataFlowOut : null,
                        calleeIdxs.Length > 0 ? (object)calleeIdxs : null,
                        f.IsEntryPoint ? 1 : 0,
                        f.BusinessLabel,
                        f.EntryPointUrl
                    });
                }
            }

            // ── impact ─────────────────────────────────────────────────
            var impact = new List<object[]>();
            if (r.ImpactMap != null)
            {
                foreach (var i in r.ImpactMap)
                {
                    var ni = ctx.EnsureNode(i.SymbolId, i.SymbolName, "?");
                    var refIdxs = i.ReferencedByIds
                        .Select(p => ctx.FileIdx(p))
                        .Where(idx => idx >= 0)
                        .Distinct()
                        .ToArray();

                    impact.Add(new object[] { ni, i.BlastRadius, refIdxs });
                }
            }

            // ── dead code ──────────────────────────────────────────────
            var dead = new List<object[]>();
            if (r.DeadCode != null)
            {
                foreach (var d in r.DeadCode)
                {
                    var ni = ctx.EnsureNode(
                        d.SymbolId, d.SymbolName, d.Kind, d.FilePath, d.LineNumber);
                    dead.Add(new object[]
                    {
                        ni,
                        KindAbbrev(d.Kind),
                        ctx.FileIdx(d.FilePath),
                        d.LineNumber
                    });
                }
            }

            // ── temporal coupling ──────────────────────────────────────
            var temporal = r.TemporalCouplings?
                .Select(t => new object[]
                    { t.FileA, t.FileB, t.CoChangeCount, t.CouplingStrength })
                .ToList();

            // ── unused packages ────────────────────────────────────────
            var unusedPkg = r.UnusedLibraries?
                .Select(u => new object[] { u.PackageName, u.Version, u.ProjectName })
                .ToList();

            // ── used packages (node-mapped) ────────────────────────────
            var usedPkg = r.UsedPackages?
                .Select(u => new object[]
                {
                    u.PackageName,
                    u.Version,
                    u.ProjectName,
                    u.ConsumingNodeIds
                        .Select(id => ctx.NodeIdx(id))
                        .Where(i => i >= 0)
                        .Distinct()
                        .ToArray()
                })
                .ToList();

            // ── test map ───────────────────────────────────────────────
            var testMap = r.TestMap?
                .Select(t => new object[]
                {
                    ctx.EnsureNode(t.TestNodeId),
                    ctx.EnsureNode(t.TargetNodeId),
                    t.CoverageType
                })
                .ToList();

            // ── assemble ───────────────────────────────────────────────
            return new
            {
                v = 1.1,
                meta = new { sln = r.SolutionName, at = r.AnalyzedAt.ToString("o") },
                stats = new
                {
                    nodes = ctx.NodeCount,
                    edges = edges.Count,
                    flows = flows.Count,
                    impact = impact.Count,
                    dead = dead.Count,
                    couplings = temporal?.Count ?? 0,
                    unused_pkg = unusedPkg?.Count ?? 0,
                    used_pkg = usedPkg?.Count ?? 0,
                    test_maps = testMap?.Count ?? 0
                },
                schemas = new
                {
                    n = new[] { "idx", "name", "kind", "file", "line", "summary", "complexity" },
                    e = new[] { "src", "tgt", "rel" },
                    fl = new[] { "node", "cc", "unreach", "dfin", "dfout", "calls", "entry", "label", "url" },
                    im = new[] { "node", "radius", "ref_files" },
                    dc = new[] { "node", "kind", "file", "line" },
                    tc = new[] { "file_a", "file_b", "n", "strength" },
                    up = new[] { "pkg", "ver", "proj" },
                    pkg = new[] { "pkg", "ver", "proj", "consumer_nodes" },
                    tm = new[] { "test_node", "target_node", "coverage_type" }
                },
                maps = new
                {
                    kind = new Dictionary<string, string>
                    {
                        { "T", "NamedType" },
                        { "M", "Method" },
                        { "P", "Property" },
                        { "F", "Field" },
                        { "N", "Namespace" },
                        { "E", "Event" }
                    },
                    rel = new Dictionary<string, string>
                    {
                        { "C", "Contains" },
                        { "In", "Inherits" },
                        { "Im", "Implements" },
                        { "Ca", "Calls" },
                        { "Re", "Returns" },
                        { "Co", "Consumes" },
                        { "Va", "Validates" }
                    }
                },
                files = ctx.Files,
                n = nodes,
                e = edges,
                fl = flows,
                im = impact,
                dc = dead,
                tc = temporal,
                up = unusedPkg,
                pkg = usedPkg,
                tm = testMap
            };
        }

        // ── TOON index bookkeeping ────────────────────────────────────

        private sealed class ToonContext
        {
            private readonly Dictionary<string, int> _fileMap =
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            private readonly List<string> _files = new List<string>();

            private readonly Dictionary<string, int> _nodeMap =
                new Dictionary<string, int>(StringComparer.Ordinal);
            private int _nodeCount;

            public List<string> Files => _files;
            public int NodeCount => _nodeCount;

            public int FileIdx(string path)
            {
                if (string.IsNullOrEmpty(path)) return -1;
                if (_fileMap.TryGetValue(path, out int idx)) return idx;
                idx = _files.Count;
                _files.Add(path);
                _fileMap[path] = idx;
                return idx;
            }

            public int RegisterNode(
                string id, string name, string kind,
                string file = null, int line = 0)
            {
                if (string.IsNullOrEmpty(id)) return -1;
                var idx = _nodeCount++;
                _nodeMap[id] = idx;
                return idx;
            }

            public int NodeIdx(string id)
            {
                if (string.IsNullOrEmpty(id)) return -1;
                return _nodeMap.TryGetValue(id, out int idx) ? idx : -1;
            }

            public int EnsureNode(
                string id, string name = null, string kind = null,
                string file = null, int line = 0)
            {
                if (string.IsNullOrEmpty(id)) return -1;
                if (_nodeMap.TryGetValue(id, out int idx)) return idx;
                return RegisterNode(id, name, kind, file, line);
            }
        }

        private static string KindAbbrev(string kind)
        {
            switch (kind)
            {
                case "NamedType": return "T";
                case "Method":    return "M";
                case "Property":  return "P";
                case "Field":     return "F";
                case "Namespace": return "N";
                case "Event":     return "E";
                default:
                    return kind != null && kind.Length >= 2
                        ? kind.Substring(0, 2) : "?";
            }
        }

        private static string RelAbbrev(string rel)
        {
            switch (rel)
            {
                case "Contains":   return "C";
                case "Inherits":   return "In";
                case "Implements": return "Im";
                case "Calls":      return "Ca";
                case "Returns":    return "Re";
                case "Consumes":   return "Co";
                case "Validates":  return "Va";
                default:
                    return rel != null && rel.Length >= 2
                        ? rel.Substring(0, 2) : "?";
            }
        }

        // ================================================================
        //  documentation.md  (Mermaid.js)
        // ================================================================

        private static string GenerateMarkdown(AnalysisResult r)
        {
            var sb = new StringBuilder();

            sb.AppendLine($"# Project Aris \u2014 {r.SolutionName}");
            sb.AppendLine($"_Analyzed: {r.AnalyzedAt:yyyy-MM-dd HH:mm:ss} UTC_");
            sb.AppendLine();

            // ── Structural Graph ───────────────────────────────────────
            sb.AppendLine("## Structural Graph");
            sb.AppendLine();
            sb.AppendLine("```mermaid");
            sb.AppendLine("graph LR");

            if (r.StructuralGraph?.Edges != null)
            {
                foreach (var edge in r.StructuralGraph.Edges.Take(100))
                {
                    var src = SanitizeMermaid(edge.SourceId);
                    var tgt = SanitizeMermaid(edge.TargetId);
                    sb.AppendLine($"  {src} -->|{edge.Relation}| {tgt}");
                }
            }

            sb.AppendLine("```");
            sb.AppendLine();

            // ── Call Graphs (one per entry-point process) ────────────────
            if (r.ExecutionFlows != null && r.ExecutionFlows.Any(f => f.Callees.Count > 0))
            {
                sb.AppendLine("## Call Graphs");
                sb.AppendLine();

                var flowLookup = r.ExecutionFlows.ToDictionary(f => f.MethodId, f => f);
                var entryPoints = r.ExecutionFlows
                    .Where(f => f.IsEntryPoint && f.Callees.Count > 0 && !IsTestMethod(f))
                    .OrderBy(f => f.MethodName)
                    .ToList();

                foreach (var ep in entryPoints)
                {
                    // BFS to collect only the nodes reachable from this entry point
                    var visited = new HashSet<string>();
                    var queue = new Queue<string>();
                    var edges = new List<KeyValuePair<string, string>>();

                    queue.Enqueue(ep.MethodId);
                    visited.Add(ep.MethodId);

                    while (queue.Count > 0)
                    {
                        var current = queue.Dequeue();
                        if (!flowLookup.TryGetValue(current, out var node))
                            continue;

                        foreach (var calleeId in node.Callees)
                        {
                            if (!flowLookup.TryGetValue(calleeId, out var calleeNode)) 
                                continue;
                                
                            if (IsTestMethod(calleeNode)) 
                                continue;

                            edges.Add(new KeyValuePair<string, string>(current, calleeId));

                            if (visited.Add(calleeId))
                                queue.Enqueue(calleeId);
                        }
                    }

                    if (edges.Count == 0) continue;

                    var title = !string.IsNullOrEmpty(ep.EntryPointUrl)
                        ? ep.EntryPointUrl
                        : ep.MethodName;
                    sb.AppendLine($"### `{title}`");
                    sb.AppendLine();
                    sb.AppendLine("```mermaid");
                    sb.AppendLine("graph TD");

                    foreach (var edge in edges.Take(40))
                    {
                        var srcFlow = flowLookup[edge.Key];
                        var tgtFlow = flowLookup[edge.Value];
                        var srcNode = SanitizeMermaid(edge.Key);
                        var tgtNode = SanitizeMermaid(edge.Value);

                        sb.AppendLine(
                            $"  {srcNode}[\"{srcFlow.MethodName}\"] --> {tgtNode}[\"{tgtFlow.MethodName}\"]");
                    }

                    sb.AppendLine("```");
                    sb.AppendLine();
                }
            }

            // ── Execution Flow ─────────────────────────────────────────
            sb.AppendLine("## Execution Flow");
            sb.AppendLine();
            sb.AppendLine("| Method | CC | Unreachable | Entry Point |");
            sb.AppendLine("|---|---|---|---|");

            if (r.ExecutionFlows != null)
            {
                foreach (var f in r.ExecutionFlows
                    .Where(x => !IsTestMethod(x))
                    .OrderByDescending(x => x.CyclomaticComplexity).Take(50))
                {
                    var unreachable = f.HasUnreachableCode ? "\u26a0\ufe0f Yes" : "No";
                    var entry = f.IsEntryPoint ? "\u2713" : "";
                    sb.AppendLine(
                        $"| `{f.MethodName}` | {f.CyclomaticComplexity} | {unreachable} | {entry} |");
                }
            }

            sb.AppendLine();

            // ── Blast Radius ───────────────────────────────────────────
            sb.AppendLine("## Impact / Blast Radius");
            sb.AppendLine();
            sb.AppendLine("| Symbol | Blast Radius |");
            sb.AppendLine("|---|---|");

            if (r.ImpactMap != null)
            {
                foreach (var i in r.ImpactMap
                    .OrderByDescending(x => x.BlastRadius).Take(50))
                {
                    sb.AppendLine($"| `{i.SymbolName}` | {i.BlastRadius} |");
                }
            }

            sb.AppendLine();

            // ── Dead Code ──────────────────────────────────────────────
            sb.AppendLine("## Dead Code");
            sb.AppendLine();

            if (r.DeadCode != null && r.DeadCode.Count > 0)
            {
                sb.AppendLine("| Symbol | Kind | File | Line |");
                sb.AppendLine("|---|---|---|---|");

                foreach (var d in r.DeadCode)
                {
                    sb.AppendLine(
                        $"| `{d.SymbolName}` | {d.Kind} | {d.FilePath} | {d.LineNumber} |");
                }
            }
            else
            {
                sb.AppendLine("_No dead code detected._");
            }

            sb.AppendLine();

            // ── Temporal Coupling ──────────────────────────────────────
            sb.AppendLine("## Temporal Coupling");
            sb.AppendLine();

            if (r.TemporalCouplings != null && r.TemporalCouplings.Count > 0)
            {
                sb.AppendLine("| File A | File B | Co-changes | Strength |");
                sb.AppendLine("|---|---|---|---|");

                foreach (var t in r.TemporalCouplings
                    .OrderByDescending(x => x.CouplingStrength))
                {
                    sb.AppendLine(
                        $"| `{t.FileA}` | `{t.FileB}` | {t.CoChangeCount} | {t.CouplingStrength:P0} |");
                }
            }
            else
            {
                sb.AppendLine("_No temporal coupling data available._");
            }

            sb.AppendLine();

            // ── Unused Libraries ───────────────────────────────────────
            sb.AppendLine("## Unused Libraries");
            sb.AppendLine();

            if (r.UnusedLibraries != null && r.UnusedLibraries.Count > 0)
            {
                sb.AppendLine("| Package | Version | Project |");
                sb.AppendLine("|---|---|---|");

                foreach (var u in r.UnusedLibraries)
                {
                    sb.AppendLine(
                        $"| `{u.PackageName}` | {u.Version} | {u.ProjectName} |");
                }
            }
            else
            {
                sb.AppendLine("_All referenced packages are in use._");
            }

            return sb.ToString();
        }

        private static string SanitizeMermaid(string label) =>
            label?.Replace(".", "_")
                  .Replace("<", "")
                  .Replace(">", "")
                  .Replace(":", "_")
                  .Replace("(", "")
                  .Replace(")", "")
                  .Replace("\"", "")
                  ?? "unknown";

        private static bool IsTestMethod(ExecutionFlowEntry flow)
        {
            if (flow.MethodName == null) return false;
            var lowerName = flow.MethodName.ToLowerInvariant();
            var lowerId = flow.MethodId?.ToLowerInvariant();
            
            // Simple heuristic based on naming conventions to exclude test methods
            return lowerName.Contains("test") 
                || lowerName.Contains("should")
                || lowerName.Contains("fact")
                || (lowerId != null && (lowerId.Contains(".tests.") || lowerId.Contains(".test.")));
        }
    }
}
