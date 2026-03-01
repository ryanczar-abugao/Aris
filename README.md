# Project Aris

**Project Aris** is a Visual Studio Extension designed to perform deep static analysis of C# solutions. It extracts rich architectural metadata and execution flow insights to output context optimized for AI ingestion, as well as human-readable markdown documentation.

## Features

- **Structural Graph Analysis**
  - Maps classes, interfaces, properties, and methods.
  - Resolves standard relationships (`Contains`, `Inherits`, `Implements`).
  - Resolves advanced semantic relationships:
    - `Consumes`: Maps DI constructor injection.
    - `Returns`: Links methods to the types they return.
    - `Validates`: Maps Validator classes to target DTOs.
  - Captures XML summaries or auto-generates them based on type structures.
  - Computes structural and cyclomatic complexity.

- **Execution Flow Analysis**
  - Traces intra-solution method call graphs.
  - Analyzes per-process call graphs starting from identified entry points.
  - Identifies API routes (`[HttpGet]`, `[HttpPost]`, etc.) to tag entry points.
  - Detects unreachable code and logs data flow components (Inputs/Outputs).
  - Computes Cyclomatic Complexity for reachable methods.

- **Impact & Blast Radius Analysis**
  - Computes the "blast radius" of symbols by checking how many distinct files and locations reference them.
  - Helps identify highly coupled, high-risk components.

- **Dead Code Detection**
  - Highlights unreferenced private members and unused internal types by cross-referencing against the entire solution.

- **Temporal Coupling Analyzer**
  - Mines local Git commit history (via LibGit2Sharp) to discover files that frequently change together.

- **Dependency & Package Mapping**
  - Analyzes the `.csproj` `PackageReference`s against `using` directives and the compilation's Semantic Model.
  - Reports **Unused Packages** that can be safely removed.
  - Reports **Used Packages** and the specific source nodes consuming them.

- **Test-to-Code Mapping**
  - Relates test methods to production code methods through naming conventions (e.g., `MethodName_ShouldDoSomething` -> `MethodName`) and Attribute inspections (`[TestClass]`, `[Fact]`, etc).

## Outputs

When triggered, the extension generates two output files inside a folder named `ArisAnalysisResults` (placed next to the `.sln` file):

1. **`context.json`**: An AI-optimized file leveraging Token-Optimized Notation (TOON). It uses indexed arrays and string abbreviation mapping to store extremely complex architectures within minimum token footprints for Large Language Model consumption.
2. **`documentation.md`**: A human-friendly report containing statistics, impact scores, and embedded Mermaid.js diagrams covering structural logic and execution workflows.

## Usage

1. Open a C# solution in Visual Studio.
2. Run the **Project Aris** analysis command via the VS Menu.
3. Track the analysis progress in the Visual Studio Status Bar and the `Project Aris` pane in the Output Window.
4. The `ArisAnalysisResults` folder will be created at the solution directory once the analysis completes.