// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Cli.Testing;

/// <summary>The modules whose unit tests run.</summary>
[Flags]
internal enum UnitTestScope
{
    None = 0,

    /// <summary>The modules of the game itself, listed with <c>&lt;Local&gt;</c>.</summary>
    Game = 1,

    /// <summary>The modules built from the clone of the engine.</summary>
    Engine = 2,

    /// <summary>The other modules: neither of the game nor of the engine.</summary>
    Dependencies = 4,

    All = Game | Engine | Dependencies,
}

/// <summary>A project of unit tests, and the module it tests.</summary>
/// <param name="Name">The name of the project.</param>
/// <param name="File">The project file.</param>
/// <param name="Module">The identifier of the module.</param>
/// <param name="Scope">Where the module comes from.</param>
internal sealed record UnitTestProject(string Name, string File, string Module, UnitTestScope Scope);

/// <summary>The unit tests that a scope selects.</summary>
/// <param name="Projects">The projects, in the order of their names.</param>
/// <param name="Packages">The modules of the scope that come from a package, which ships no tests.</param>
internal sealed record UnitTestSet(IReadOnlyList<UnitTestProject> Projects, IReadOnlyList<string> Packages);

/// <summary>Finds the projects of unit tests: <c>&lt;Module&gt;.Tests</c>, next to the folder of each module.</summary>
internal static class UnitTestDiscovery
{
    private const string Suffix = ".Tests";

    /// <summary>Tells whether a module of the game itself has unit tests, without resolving the modules.</summary>
    public static bool GameHasTests(GameFiles files) =>
        files.Project.Modules.Any(e => e.Path is { } path && ProjectOf(Path.GetFullPath(Path.Combine(files.Root, path))) is not null);

    /// <summary>Finds the unit tests of the modules of a scope.</summary>
    public static UnitTestSet Find(Resolution resolution, UnitTestScope scope)
    {
        var projects = new List<UnitTestProject>();
        var packages = new List<string>();
        foreach (ResolvedModule module in resolution.Modules)
        {
            UnitTestScope own = ScopeOf(module);
            if (!scope.HasFlag(own))
            {
                continue;
            }

            if (module.Folder is not { } folder)
            {
                packages.Add(module.Id);
            }
            else if (ProjectOf(folder) is { } project)
            {
                projects.Add(new UnitTestProject(Path.GetFileNameWithoutExtension(project), project, module.Id, own));
            }
        }

        return new UnitTestSet(
            projects.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            packages.Order(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static UnitTestScope ScopeOf(ResolvedModule module) =>
        module.Origin == ModuleOrigin.Local ? UnitTestScope.Game
        : module.Folder is { } folder && ModuleResolver.CloneOf(folder) is { } clone && EngineClone.Is(clone) ? UnitTestScope.Engine
        : UnitTestScope.Dependencies;

    private static string? ProjectOf(string moduleFolder)
    {
        string project = GameGenerator.AuxiliaryProject(moduleFolder, Suffix);
        return File.Exists(project) ? project : null;
    }
}
