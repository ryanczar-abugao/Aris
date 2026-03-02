using Aris.Analysis;
using Aris.Analysis.Analyzers;
using Aris.Export;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.ComponentModel.Design;
using System.IO;
using System.Threading;
using Task = System.Threading.Tasks.Task;

namespace Aris.Commands
{
    internal sealed class AnalyzeCommand
    {
        public static readonly Guid CommandSet =
            new Guid("754a32b0-8888-4444-9999-6f9a0c2834b1");

        public const int CommandId = 0x0100;

        private static readonly Guid OutputPaneGuid =
            new Guid("E13B7A64-4E9F-4C84-B9E5-A1F2D3C4E5F6");

        private readonly AsyncPackage _package;

        private AnalyzeCommand(AsyncPackage package, OleMenuCommandService commandService)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));

            var menuCommandId = new CommandID(CommandSet, CommandId);
            var menuItem = new MenuCommand(Execute, menuCommandId);
            commandService.AddCommand(menuItem);
        }

        public static AnalyzeCommand Instance { get; private set; }

        public static async Task InitializeAsync(AsyncPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);

            var commandService = await package.GetServiceAsync(typeof(IMenuCommandService))
                as OleMenuCommandService;

            Instance = new AnalyzeCommand(package, commandService);
        }

        private void Execute(object sender, EventArgs e)
        {
            _package.JoinableTaskFactory.RunAsync(async () =>
            {
                var cts = new CancellationTokenSource();
                var ct = cts.Token;

                try
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);

                    var statusBar = (IVsStatusbar)await _package.GetServiceAsync(typeof(SVsStatusbar));
                    var outputWindow = (IVsOutputWindow)await _package.GetServiceAsync(typeof(SVsOutputWindow));
                    var componentModel = (IComponentModel)await _package.GetServiceAsync(typeof(SComponentModel));
                    var workspace = componentModel.GetService<VisualStudioWorkspace>();
                    var solution = workspace.CurrentSolution;

                    var solutionPath = solution.FilePath;
                    if (string.IsNullOrEmpty(solutionPath))
                    {
                        VsShellUtilities.ShowMessageBox(
                            _package,
                            "No solution is currently open.",
                            "Project Aris",
                            OLEMSGICON.OLEMSGICON_WARNING,
                            OLEMSGBUTTON.OLEMSGBUTTON_OK,
                            OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                        return;
                    }

                    var outputDir = Path.Combine(Path.GetDirectoryName(solutionPath), ".aris");

                    var paneGuid = OutputPaneGuid;
                    outputWindow.CreatePane(ref paneGuid, "Project Aris", 1, 1);
                    outputWindow.GetPane(ref paneGuid, out var pane);
                    pane.Activate();

                    var progress = new StatusBarProgress(statusBar, pane);
                    progress.Report("Project Aris: Starting analysis...");

                    await Task.Run(async () =>
                    {
                        var orchestrator = new ArisOrchestrator(
                            new StructuralGraphAnalyzer(),
                            new ExecutionFlowAnalyzer(),
                            new ImpactRadiusAnalyzer(),
                            new DeadCodeAnalyzer(),
                            new TemporalCouplingAnalyzer(),
                            new UnusedLibrariesAnalyzer(),
                            new TestMapAnalyzer());

                        var result = await orchestrator.RunAsync(solution, ct, progress);

                        var exporter = new AnalysisExporter();
                        await exporter.ExportAsync(result, outputDir, ct);

                        progress.Report(
                            $"Project Aris: Complete. Output written to {outputDir}");
                    }, ct);
                }
                catch (OperationCanceledException)
                {
                    // User cancelled — silently stop.
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                    VsShellUtilities.ShowMessageBox(
                        _package,
                        $"Aris analysis failed:\n{ex.Message}",
                        "Project Aris",
                        OLEMSGICON.OLEMSGICON_CRITICAL,
                        OLEMSGBUTTON.OLEMSGBUTTON_OK,
                        OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                }
            });
        }
    }

    internal sealed class StatusBarProgress : IProgress<string>
    {
        private readonly IVsStatusbar _statusBar;
        private readonly IVsOutputWindowPane _pane;

        public StatusBarProgress(IVsStatusbar statusBar, IVsOutputWindowPane pane)
        {
            _statusBar = statusBar;
            _pane = pane;
        }

        public void Report(string value)
        {
            _pane.OutputStringThreadSafe(
                $"[{DateTime.Now:HH:mm:ss}] {value}{Environment.NewLine}");

            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                _statusBar.SetText(value);
            });
        }
    }
}
