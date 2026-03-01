using Aris.Commands;
using Microsoft.VisualStudio.Shell;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Task = System.Threading.Tasks.Task;

namespace Aris
{
    /// <summary>
    /// Async-loaded VS package for Project Aris.
    /// Activates only when a C# project is present in the solution.
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuidString)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideAutoLoad(UIContextGuid, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideUIContextRule(
        UIContextGuid,
        name: "C# Solution Loaded",
        expression: "CSharpProject",
        termNames: new[] { "CSharpProject" },
        termValues: new[] { "SolutionHasProjectCapability:CSharp" })]
    public sealed class ArisPackage : AsyncPackage
    {
        public const string PackageGuidString = "57d82b9d-990f-4a6a-886f-eb16f0196cac";
        public const string UIContextGuid = "b3e7c4a1-2d8f-4e6a-9c0b-d5f1a2e34b67";

        protected override async Task InitializeAsync(
            CancellationToken cancellationToken,
            IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            await AnalyzeCommand.InitializeAsync(this);
        }
    }
}
