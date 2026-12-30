// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Manifests;

namespace Nobara.Cli;

/// <summary>Recognizes a clone of the engine: the folder that holds the project of the core.</summary>
internal static class EngineClone
{
    /// <summary>The project of the core, relative to the root of the clone.</summary>
    public const string CoreProjectPath = "src/Core/Nobara.Core/Nobara.Core.csproj";

    /// <summary>Gets the path of the project of the core in a clone.</summary>
    public static string CoreProject(string root) => Path.Combine(root, "src", "Core", "Nobara.Core", "Nobara.Core.csproj");

    /// <summary>Tells whether a folder is the root of a clone of the engine.</summary>
    public static bool Is(string root) => File.Exists(CoreProject(root));
}

/// <summary>A module of a repository: its manifest and its project.</summary>
internal sealed record RepositoryModule(ModuleManifest Manifest, string ProjectFile)
{
    public string Folder => Path.GetDirectoryName(ProjectFile)!;
}

/// <summary>A clone on disk whose modules are built from sources: the engine, or a module repository.</summary>
internal sealed class SourceRepository
{
    public required string Root { get; init; }

    /// <summary>Gets the content of <c>repository.nobara</c>, or <see langword="null"/> for the engine, which has none.</summary>
    public RepositoryManifest? Manifest { get; init; }

    public required IReadOnlyList<RepositoryModule> Modules { get; init; }

    /// <summary>Gets the module repositories that <c>repository.nobara</c> names.</summary>
    public List<SourceRepository> Cited { get; } = [];
}

/// <summary>
/// A module repository with every clone it builds against: the engine, the
/// module repositories it names, and those they name in turn.
/// </summary>
internal sealed class RepositoryGraph
{
    private RepositoryGraph(SourceRepository own, SourceRepository engine)
    {
        Own = own;
        Engine = engine;
        Repositories = Closure(own);
    }

    /// <summary>Gets the module repository that the graph was read from.</summary>
    public SourceRepository Own { get; }

    public SourceRepository Engine { get; }

    /// <summary>Gets the module repositories: <see cref="Own"/> first, without the engine.</summary>
    public IReadOnlyList<SourceRepository> Repositories { get; }

    /// <summary>Gets every module that the repository can use, its own included.</summary>
    public IEnumerable<RepositoryModule> Modules => Repositories.Append(Engine).SelectMany(r => r.Modules);

    /// <summary>Tells whether a folder holds a <c>repository.nobara</c>.</summary>
    public static bool IsModuleRepository(string root) => File.Exists(Path.Combine(root, GameFiles.RepositoryFile));

    /// <summary>Tells whether two full paths are the same folder.</summary>
    public static bool SameFolder(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a module repository and the clones it builds against.</summary>
    /// <returns>The graph, or <see langword="null"/> when a problem was found; the problems are in <paramref name="diagnostics"/>.</returns>
    public static RepositoryGraph? Load(string root, DiagnosticBag diagnostics)
    {
        int errors = diagnostics.ErrorCount;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (GameFiles.ReadRepository(root, diagnostics) is not RepositoryManifest manifest)
        {
            return null;
        }

        string engineRoot = CloneFolder(root, manifest.Engine);
        if (!Directory.Exists(engineRoot))
        {
            diagnostics.Error(CliCodes.Clone, $"the clone of the engine '{engineRoot}' does not exist", manifest.Engine.Location);
            return null;
        }

        if (!EngineClone.Is(engineRoot))
        {
            diagnostics.Error(CliCodes.Clone, $"'{engineRoot}' is not a clone of the engine: it has no {EngineClone.CoreProjectPath}", manifest.Engine.Location);
            return null;
        }

        var engine = new SourceRepository { Root = engineRoot, Modules = RepositoryGenerator.Modules(engineRoot, diagnostics) };
        var own = new SourceRepository { Root = root, Manifest = manifest, Modules = RepositoryGenerator.Modules(root, diagnostics) };
        LoadCited(own, engineRoot, diagnostics);
        if (diagnostics.ErrorCount != errors)
        {
            return null;
        }

        var graph = new RepositoryGraph(own, engine);
        graph.CheckModules(diagnostics);
        return diagnostics.ErrorCount == errors ? graph : null;
    }

    /// <summary>
    /// Writes the module map of every clone of the graph. The SDK reads the
    /// map of the clone that holds a project, whichever solution builds it,
    /// and a fresh clone has none.
    /// </summary>
    public void WriteMaps()
    {
        WriteMap(Engine.Root, Engine.Modules);
        foreach (SourceRepository repository in Repositories)
        {
            WriteMap(repository.Root, Closure(repository).Append(Engine).SelectMany(r => r.Modules));
        }
    }

    private void WriteMap(string root, IEnumerable<RepositoryModule> modules)
    {
        string generated = Path.Combine(root, "obj", "nobara");
        Files.WriteIfChanged(Path.Combine(generated, "modules.props"), ModuleMap.Write(generated, Engine.Root, modules.Select(m => (m.Manifest.Id, m.ProjectFile))));
    }

    private static void LoadCited(SourceRepository own, string engineRoot, DiagnosticBag diagnostics)
    {
        var loaded = new Dictionary<string, SourceRepository>(StringComparer.OrdinalIgnoreCase) { [own.Root] = own };
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<SourceRepository>([own]);
        while (pending.TryDequeue(out SourceRepository? repository))
        {
            foreach (RepositoryClone clone in repository.Manifest!.Repositories)
            {
                string folder = CloneFolder(repository.Root, clone);
                if (loaded.TryGetValue(folder, out SourceRepository? known))
                {
                    repository.Cited.Add(known);
                    continue;
                }

                // Named by several repositories, a faulty clone is reported once.
                if (!refused.Add(folder))
                {
                    continue;
                }

                if (!Directory.Exists(folder))
                {
                    diagnostics.Error(CliCodes.Clone, $"the clone of the module repository '{folder}' does not exist", clone.Location);
                    continue;
                }

                if (!IsModuleRepository(folder))
                {
                    diagnostics.Error(CliCodes.Clone, $"'{folder}' is not a module repository: it has no {GameFiles.RepositoryFile}", clone.Location);
                    continue;
                }

                if (GameFiles.ReadRepository(folder, diagnostics) is not RepositoryManifest manifest)
                {
                    continue;
                }

                string otherEngine = CloneFolder(folder, manifest.Engine);
                if (!SameFolder(otherEngine, engineRoot))
                {
                    diagnostics.Error(CliCodes.OtherClone, $"the module repository '{manifest.Name}' builds against the engine clone '{otherEngine}', and '{own.Manifest!.Name}' against '{engineRoot}'; both must name the same clone", manifest.Engine.Location);
                    continue;
                }

                var cited = new SourceRepository { Root = folder, Manifest = manifest, Modules = RepositoryGenerator.Modules(folder, diagnostics) };
                loaded.Add(folder, cited);
                repository.Cited.Add(cited);
                pending.Enqueue(cited);
            }
        }
    }

    private void CheckModules(DiagnosticBag diagnostics)
    {
        var provided = new Dictionary<string, RepositoryModule>(StringComparer.OrdinalIgnoreCase);
        foreach (RepositoryModule module in Engine.Modules.Concat(Repositories.SelectMany(r => r.Modules)))
        {
            if (!provided.TryAdd(module.Manifest.Id, module))
            {
                diagnostics.Error("NRC200", $"module '{module.Manifest.Id}' is provided twice: '{provided[module.Manifest.Id].Folder}' and '{module.Folder}'", module.Manifest.Location);
            }
        }

        // An optional dependency is a compile-time reference too.
        foreach (SourceRepository repository in Repositories)
        {
            var known = Closure(repository).Append(Engine).SelectMany(r => r.Modules).Select(m => m.Manifest.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (RepositoryModule module in repository.Modules)
            {
                foreach (ModuleDependency dependency in module.Manifest.Dependencies.Where(d => !known.Contains(d.Id)))
                {
                    diagnostics.Error(CliCodes.UnknownModule, $"module '{module.Manifest.Id}' depends on '{dependency.Id}', which is neither in the repository '{repository.Manifest!.Name}', nor in the engine clone '{Engine.Root}', nor in a repository that '{repository.Manifest.File}' names", dependency.Location);
                }
            }
        }
    }

    private static List<SourceRepository> Closure(SourceRepository from)
    {
        var result = new List<SourceRepository> { from };
        for (int i = 0; i < result.Count; i++)
        {
            result.AddRange(result[i].Cited.Except(result).ToList());
        }

        return result;
    }

    private static string CloneFolder(string root, RepositoryClone clone) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, clone.Path)));
}
