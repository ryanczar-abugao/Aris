using Microsoft.CodeAnalysis;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Aris.Analysis
{
    /// <summary>
    /// SOLID interface for every Aris analysis pass.
    /// Each implementation is responsible for exactly one concern.
    /// </summary>
    public interface ICodeAnalyzer<TResult>
    {
        string Name { get; }
        Task<TResult> AnalyzeAsync(
            Solution solution,
            CancellationToken ct,
            IProgress<string> progress);
    }
}
