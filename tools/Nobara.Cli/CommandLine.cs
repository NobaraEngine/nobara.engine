// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Cli.Running;
using Nobara.Cli.Testing;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Manifests;

namespace Nobara.Cli;

/// <summary>Reads the command line and runs a command.</summary>
internal static class CommandLine
{
    /// <summary>Exit code of a command that succeeded.</summary>
    public const int Success = 0;

    /// <summary>Exit code of a command that found problems.</summary>
    public const int Failure = 1;

    /// <summary>Exit code of a command line that cannot be understood.</summary>
    public const int Usage = 2;

    public const string Help = """
        Usage: nobara <command> [options]

        Commands:
          generate              Generate the solution, the module map, the lock file, and
                                the entry assembly of the game; in the engine repository
                                or in a module repository (repository.nobara), the
                                solution and the module map.
          build [target]        Build a target of build.nobara, or every target, into
                                out/<target>/, and pack it into out/<target>.zip.
          package [target]      Pack a built target, or every target, into out/<target>.zip.
          docs                  Update the generated sections of the module sheets.
          run <target...> [-- <arguments>]
                                Build the targets for development when out of date,
                                start them with hot reload, and wait for them to end;
                                the arguments after -- go to the game.
          test [scenario...]    Run the unit tests of the modules of the game, then the
                                scenarios of scenarios/: build their targets when out of
                                date, start their processes, check their output and their
                                measures. With names (* matches any text), run these
                                scenarios only.

        Options:
          -C, --directory <dir> Run in this folder instead of the current one.
          --check               generate, docs: fail when a file kept in version control
                                is out of date, without changing it.
          --development         build: a development build (debug, no ReadyToRun, no
                                archive) whose executable accepts --hot-reload.
          --game, --engine, --deps, --all
                                test: run the unit tests of the modules of the game (the
                                default), of the engine, of the other modules, or of all
                                of them; they combine. The scenarios run with --game and
                                --all.
          --unit-tests          test: run the unit tests only.
          --scenarios           test: run the scenarios only.
          --filter <expression> test: run only the unit tests that match, and no scenario;
                                the syntax is the one of dotnet test --filter.
          --without <name>      test: skip what needs this capability, such as gpu, and
                                the unit tests of this category; repeat it, or separate
                                names with commas.
          --no-build            run, test: use the targets and the unit tests as they are,
                                never build them.
          --rebuild             run, test: build every target and project of unit tests
                                that is used once, even when it is up to date.
          --data <dir>          run: the data folder of the game, instead of
                                out/run/<target>/.
          --nologo              run: do not show the logo.
          --report <file>       test: write the report there instead of
                                out/test/report.json.
          -h, --help            Show this help.
          --version             Show the version of the tool.
        """;

    /// <summary>Runs a command.</summary>
    /// <param name="args">The arguments.</param>
    /// <param name="currentDirectory">The folder the tool runs in.</param>
    /// <param name="reporter">Receives the output.</param>
    /// <returns>The exit code: <see cref="Success"/>, <see cref="Failure"/>, or <see cref="Usage"/>.</returns>
    public static int Run(string[] args, string currentDirectory, Reporter reporter)
    {
        string? command = null;
        string? target = null;
        string directory = currentDirectory;
        bool check = false;
        bool development = false;
        bool noBuild = false;
        bool rebuild = false;
        string? report = null;
        string? data = null;
        bool noLogo = false;
        UnitTestScope scope = UnitTestScope.None;
        bool unitTestsOnly = false;
        bool scenariosOnly = false;
        string? filter = null;
        var without = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scenarios = new List<string>();
        var runTargets = new List<string>();
        string[] gameArguments = [];
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h" or "--help" or "help":
                    reporter.Info(Help);
                    return Success;
                case "--version":
                    reporter.Info(GameGenerator.EngineVersion);
                    return Success;
                case "--check":
                    check = true;
                    break;
                case "--development":
                    development = true;
                    break;
                case "--no-build":
                    noBuild = true;
                    break;
                case "--rebuild":
                    rebuild = true;
                    break;
                case "--game":
                    scope |= UnitTestScope.Game;
                    break;
                case "--engine":
                    scope |= UnitTestScope.Engine;
                    break;
                case "--deps":
                    scope |= UnitTestScope.Dependencies;
                    break;
                case "--all":
                    scope = UnitTestScope.All;
                    break;
                case "--unit-tests":
                    unitTestsOnly = true;
                    break;
                case "--scenarios":
                    scenariosOnly = true;
                    break;
                case "--filter":
                    if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]))
                    {
                        return UsageError(reporter, "--filter needs an expression.");
                    }

                    filter = args[i];
                    break;
                case "--without" or "--report":
                    if (++i == args.Length)
                    {
                        return UsageError(reporter, $"{args[i - 1]} needs a {(args[i - 1] == "--report" ? "file" : "capability")}.");
                    }

                    if (args[i - 1] == "--report")
                    {
                        report = args[i];
                    }
                    else
                    {
                        without.UnionWith(args[i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    }

                    break;
                case "--nologo":
                    noLogo = true;
                    break;
                case "--data":
                    if (++i == args.Length)
                    {
                        return UsageError(reporter, "--data needs a folder.");
                    }

                    data = args[i];
                    break;
                case "--" when command == "run":
                    gameArguments = args[(i + 1)..];
                    i = args.Length;
                    break;
                case "-C" or "--directory":
                    if (++i == args.Length)
                    {
                        return UsageError(reporter, $"{args[i - 1]} needs a folder.");
                    }

                    directory = Path.GetFullPath(Path.Combine(currentDirectory, args[i]));
                    break;
                case var option when option.StartsWith('-'):
                    return UsageError(reporter, $"unknown option '{option}'.");
                case var word when command is null:
                    command = word;
                    break;
                case var word when target is null && command is "build" or "package":
                    target = word;
                    break;
                case var word when command == "test":
                    scenarios.Add(word);
                    break;
                case var word when command == "run":
                    runTargets.Add(word);
                    break;
                default:
                    return UsageError(reporter, $"unexpected argument '{args[i]}'.");
            }
        }

        if (command is null)
        {
            reporter.Info(Help);
            return Usage;
        }

        if (!Directory.Exists(directory))
        {
            return UsageError(reporter, $"the folder '{directory}' does not exist.");
        }

        if ((check && command is not ("generate" or "docs")) || (development && command != "build"))
        {
            return UsageError(reporter, $"{(check ? "--check" : "--development")} does not apply to '{command}'.");
        }

        if (command != "test" && (report is not null || without.Count > 0))
        {
            return UsageError(reporter, "--without and --report apply to 'test' only.");
        }

        bool selectsUnitTests = scope != UnitTestScope.None || unitTestsOnly || filter is not null;
        if (command != "test" && (selectsUnitTests || scenariosOnly))
        {
            return UsageError(reporter, "--game, --engine, --deps, --all, --unit-tests, --scenarios, and --filter apply to 'test' only.");
        }

        if (selectsUnitTests && (scenarios.Count > 0 || scenariosOnly))
        {
            return UsageError(reporter, $"{(scenariosOnly ? "--scenarios" : $"the scenario '{scenarios[0]}'")} selects scenarios only: it cannot be used with --game, --engine, --deps, --all, --unit-tests, or --filter.");
        }

        if (command is not ("run" or "test") && (noBuild || rebuild))
        {
            return UsageError(reporter, "--no-build and --rebuild apply to 'run' and 'test' only.");
        }

        if (command != "run" && (data is not null || noLogo))
        {
            return UsageError(reporter, $"{(noLogo ? "--nologo" : "--data")} applies to 'run' only.");
        }

        if (noBuild && rebuild)
        {
            return UsageError(reporter, "--no-build and --rebuild cannot be used together.");
        }

        if (command == "run")
        {
            var options = new RunOptions { Targets = runTargets, NoBuild = noBuild, Rebuild = rebuild, Data = data, NoLogo = noLogo, Arguments = gameArguments, WorkingDirectory = currentDirectory };
            return RunCommand.Run(directory, options, reporter);
        }

        // A scope option replaces the default one; the scenarios belong to the game.
        UnitTestScope selected = scope == UnitTestScope.None ? UnitTestScope.Game : scope;
        var testOptions = new TestOptions
        {
            Without = without,
            NoBuild = noBuild,
            Rebuild = rebuild,
            UnitTests = scenariosOnly || scenarios.Count > 0 ? UnitTestScope.None : selected,
            Scenarios = !unitTestsOnly && filter is null && selected.HasFlag(UnitTestScope.Game),
            Filter = filter,
        };
        bool ok = command switch
        {
            "generate" => Generate(directory, check, reporter),
            "build" => Build(directory, target, development, reporter),
            "package" => Package(directory, target, reporter),
            "docs" => ModuleSheets.Update(directory, check, reporter),
            "test" => TestCommand.Run(directory, scenarios, testOptions, report, reporter),
            _ => UsageCommand(reporter, command),
        };

        return command is "generate" or "build" or "package" or "docs" or "test" ? (ok ? Success : Failure) : Usage;
    }

    private static bool Generate(string directory, bool check, Reporter reporter)
    {
        if (RepositoryGenerator.Applies(directory))
        {
            return RepositoryGenerator.Generate(directory, check, reporter);
        }

        GameFiles? files = Read(directory, engine: false, build: false, reporter);
        return files is not null && GameGenerator.Generate(files, check, reporter) is not null;
    }

    private static bool Build(string directory, string? target, bool development, Reporter reporter)
    {
        // Step 1: the three files and the lock file, then the modules.
        GameFiles? files = Read(directory, engine: true, build: true, reporter);
        if (files is null)
        {
            return false;
        }

        Resolution? resolution = GameGenerator.Generate(files, check: false, reporter);
        return resolution is not null && new TargetBuilder(files, resolution, reporter) { Development = development }.Build(target);
    }

    private static bool Package(string directory, string? target, Reporter reporter)
    {
        GameFiles? files = Read(directory, engine: false, build: true, reporter);
        if (files is null)
        {
            return false;
        }

        var builder = new TargetBuilder(files, new Resolution { Modules = [] }, reporter);
        IEnumerable<BuildTarget> targets = files.Build!.Targets.Where(t => target is null || string.Equals(t.Name, target, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!targets.Any())
        {
            reporter.Error($"{files.Build.File}: target '{target}' is not declared.");
            return false;
        }

        return targets.All(builder.Package);
    }

    private static GameFiles? Read(string directory, bool engine, bool build, Reporter reporter)
    {
        var diagnostics = new DiagnosticBag();
        GameFiles? files = GameFiles.Read(directory, engine, build, diagnostics);
        reporter.Report(diagnostics.Items);
        return files;
    }

    private static bool UsageCommand(Reporter reporter, string command)
    {
        UsageError(reporter, $"unknown command '{command}'.");
        return false;
    }

    private static int UsageError(Reporter reporter, string message)
    {
        reporter.Error(message + " Run nobara --help.");
        return Usage;
    }
}
