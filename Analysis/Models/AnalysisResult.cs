using System;
using System.Collections.Generic;

namespace Aris.Analysis.Models
{
    public sealed class AnalysisResult
    {
        public string SolutionName { get; set; }
        public DateTime AnalyzedAt { get; set; }
        public StructuralGraph StructuralGraph { get; set; }
        public List<ExecutionFlowEntry> ExecutionFlows { get; set; }
        public List<ImpactEntry> ImpactMap { get; set; }
        public List<DeadCodeEntry> DeadCode { get; set; }
        public List<TemporalCouplingEntry> TemporalCouplings { get; set; }
        public List<UnusedLibraryEntry> UnusedLibraries { get; set; }
        public List<UsedPackageEntry> UsedPackages { get; set; }
        public List<TestMapEntry> TestMap { get; set; }
    }

    // ── Structural Graph ──────────────────────────────────────────────

    public sealed class StructuralGraph
    {
        public List<SymbolNode> Nodes { get; set; } = new List<SymbolNode>();
        public List<SymbolEdge> Edges { get; set; } = new List<SymbolEdge>();
    }

    public sealed class SymbolNode
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public string FilePath { get; set; }
        public int LineNumber { get; set; }
        public string Summary { get; set; }
        public int Complexity { get; set; }
    }

    public sealed class SymbolEdge
    {
        public string SourceId { get; set; }
        public string TargetId { get; set; }
        public string Relation { get; set; }
    }

    // ── Execution Flow ────────────────────────────────────────────────

    public sealed class ExecutionFlowEntry
    {
        public string MethodId { get; set; }
        public string MethodName { get; set; }
        public int CyclomaticComplexity { get; set; }
        public List<string> DataFlowIn { get; set; } = new List<string>();
        public List<string> DataFlowOut { get; set; } = new List<string>();
        public List<string> Callees { get; set; } = new List<string>();
        public bool HasUnreachableCode { get; set; }
        public bool IsEntryPoint { get; set; }
        public string BusinessLabel { get; set; }
        public string EntryPointUrl { get; set; }
    }

    // ── Impact / Blast Radius ─────────────────────────────────────────

    public sealed class ImpactEntry
    {
        public string SymbolId { get; set; }
        public string SymbolName { get; set; }
        public List<string> ReferencedByIds { get; set; } = new List<string>();
        public int BlastRadius { get; set; }
    }

    // ── Dead Code ─────────────────────────────────────────────────────

    public sealed class DeadCodeEntry
    {
        public string SymbolId { get; set; }
        public string SymbolName { get; set; }
        public string Kind { get; set; }
        public string FilePath { get; set; }
        public int LineNumber { get; set; }
        public int ReferenceCount { get; set; }
    }

    // ── Temporal Coupling ─────────────────────────────────────────────

    public sealed class TemporalCouplingEntry
    {
        public string FileA { get; set; }
        public string FileB { get; set; }
        public int CoChangeCount { get; set; }
        public double CouplingStrength { get; set; }
    }

    // ── Packages ──────────────────────────────────────────────────────

    public sealed class UnusedLibraryEntry
    {
        public string PackageName { get; set; }
        public string Version { get; set; }
        public string ProjectName { get; set; }
        public List<string> ProvidedNamespaces { get; set; } = new List<string>();
    }

    public sealed class UsedPackageEntry
    {
        public string PackageName { get; set; }
        public string Version { get; set; }
        public string ProjectName { get; set; }
        public List<string> ConsumingNodeIds { get; set; } = new List<string>();
    }

    public sealed class PackageAnalysisResult
    {
        public IReadOnlyList<UnusedLibraryEntry> Unused { get; set; }
        public IReadOnlyList<UsedPackageEntry> Used { get; set; }
    }

    // ── Test Mapping ──────────────────────────────────────────────────

    public sealed class TestMapEntry
    {
        public string TestNodeId { get; set; }
        public string TargetNodeId { get; set; }
        public string CoverageType { get; set; }
    }
}
