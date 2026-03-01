using Aris.Analysis.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Aris.Analysis.Analyzers
{
    /// <summary>
    /// Compares NuGet <c>PackageReference</c> entries in each project file against
    /// the <c>using</c> directives actually present in source code.
    /// Returns both unused packages and a used-packages map that links
    /// each consumed package back to the source nodes that import it.
    /// </summary>
    public sealed class UnusedLibrariesAnalyzer
        : ICodeAnalyzer<PackageAnalysisResult>
    {
        public string Name => "Package Analysis";

        public async Task<PackageAnalysisResult> AnalyzeAsync(
            Solution solution, CancellationToken ct, IProgress<string> progress)
        {
            var unused = new List<UnusedLibraryEntry>();
            var used = new List<UsedPackageEntry>();

            foreach (var project in solution.Projects)
            {
                ct.ThrowIfCancellationRequested();

                progress.Report(
                    $"Packages: Collecting usings in {project.Name}...");

                var perDoc = await CollectPerDocumentNamespacesAsync(project, ct);
                var allUsed = new HashSet<string>(
                    perDoc.Values.SelectMany(s => s.Namespaces));

                var packages = GetPackageReferences(project.FilePath);
                if (packages.Count == 0) continue;

                var compilation = await project.GetCompilationAsync(ct);
                if (compilation == null) continue;

                progress.Report(
                    $"Packages: Checking {packages.Count} packages in {project.Name}...");

                foreach (var pkg in packages)
                {
                    ct.ThrowIfCancellationRequested();

                    var assemblyNamespaces =
                        GetNamespacesFromReferencedAssemblies(compilation, pkg.PackageName);

                    var matchedNs = assemblyNamespaces
                        .Where(ns => allUsed.Contains(ns))
                        .ToHashSet();

                    if (assemblyNamespaces.Count > 0 && matchedNs.Count == 0)
                    {
                        pkg.ProvidedNamespaces = assemblyNamespaces;
                        unused.Add(pkg);
                    }
                    else if (matchedNs.Count > 0)
                    {
                        var consumers = perDoc
                            .Where(kv => kv.Value.Namespaces.Any(n => matchedNs.Contains(n)))
                            .SelectMany(kv => kv.Value.DeclaredTypeIds)
                            .Distinct()
                            .ToList();

                        used.Add(new UsedPackageEntry
                        {
                            PackageName = pkg.PackageName,
                            Version = pkg.Version,
                            ProjectName = pkg.ProjectName,
                            ConsumingNodeIds = consumers
                        });
                    }
                }
            }

            return new PackageAnalysisResult { Unused = unused, Used = used };
        }

        // ── per-document namespace + declared-type tracking ───────────

        private sealed class DocInfo
        {
            public HashSet<string> Namespaces = new HashSet<string>();
            public List<string> DeclaredTypeIds = new List<string>();
        }

        private static async Task<Dictionary<string, DocInfo>> CollectPerDocumentNamespacesAsync(
            Project project, CancellationToken ct)
        {
            var result = new Dictionary<string, DocInfo>();

            foreach (var document in project.Documents)
            {
                ct.ThrowIfCancellationRequested();

                var root = await document.GetSyntaxRootAsync(ct);
                var compilationUnit = root as CompilationUnitSyntax;
                if (compilationUnit == null) continue;

                var info = new DocInfo();

                foreach (var u in compilationUnit.Usings)
                {
                    if (u.Name != null)
                        info.Namespaces.Add(u.Name.ToString());
                }

                foreach (var nsDecl in compilationUnit.Members
                             .OfType<NamespaceDeclarationSyntax>())
                {
                    CollectUsingsFromNamespace(nsDecl, info.Namespaces);
                }

                var model = await document.GetSemanticModelAsync(ct);
                if (model != null)
                {
                    foreach (var typeDecl in root.DescendantNodes()
                                 .OfType<TypeDeclarationSyntax>())
                    {
                        var symbol = model.GetDeclaredSymbol(typeDecl, ct);
                        if (symbol != null)
                            info.DeclaredTypeIds.Add(
                                symbol.ToDisplayString(
                                    SymbolDisplayFormat.FullyQualifiedFormat));
                    }
                }

                var key = document.FilePath ?? document.Name;
                result[key] = info;
            }

            return result;
        }

        private static void CollectUsingsFromNamespace(
            NamespaceDeclarationSyntax nsDecl, HashSet<string> usedNamespaces)
        {
            foreach (var u in nsDecl.Usings)
            {
                if (u.Name != null)
                    usedNamespaces.Add(u.Name.ToString());
            }

            foreach (var child in nsDecl.Members.OfType<NamespaceDeclarationSyntax>())
            {
                CollectUsingsFromNamespace(child, usedNamespaces);
            }
        }

        private static List<UnusedLibraryEntry> GetPackageReferences(string projectFilePath)
        {
            var packages = new List<UnusedLibraryEntry>();
            if (string.IsNullOrEmpty(projectFilePath) || !File.Exists(projectFilePath))
                return packages;

            try
            {
                var doc = XDocument.Load(projectFilePath);

                foreach (var element in doc.Descendants()
                             .Where(e => e.Name.LocalName == "PackageReference"))
                {
                    var name = element.Attribute("Include")?.Value;
                    var version = element.Attribute("Version")?.Value ?? "";

                    if (!string.IsNullOrEmpty(name))
                    {
                        packages.Add(new UnusedLibraryEntry
                        {
                            PackageName = name,
                            Version = version,
                            ProjectName =
                                Path.GetFileNameWithoutExtension(projectFilePath),
                            ProvidedNamespaces = new List<string>()
                        });
                    }
                }
            }
            catch
            {
                // Project file parse failure — skip gracefully.
            }

            return packages;
        }

        private static List<string> GetNamespacesFromReferencedAssemblies(
            Compilation compilation, string packageName)
        {
            var namespaces = new List<string>();

            foreach (var reference in compilation.References)
            {
                var symbol = compilation.GetAssemblyOrModuleSymbol(reference);

                if (symbol is IAssemblySymbol assembly &&
                    IsPackageAssembly(assembly.Name, packageName))
                {
                    CollectNamespaces(assembly.GlobalNamespace, namespaces);
                }
            }

            return namespaces;
        }

        private static bool IsPackageAssembly(string assemblyName, string packageName)
        {
            return assemblyName.Equals(packageName, StringComparison.OrdinalIgnoreCase) ||
                   assemblyName.StartsWith(
                       packageName + ".", StringComparison.OrdinalIgnoreCase);
        }

        private static void CollectNamespaces(
            INamespaceSymbol ns, List<string> result)
        {
            if (!ns.IsGlobalNamespace && ns.GetTypeMembers().Any())
                result.Add(ns.ToDisplayString());

            foreach (var child in ns.GetNamespaceMembers())
                CollectNamespaces(child, result);
        }
    }
}
