// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.ComponentModel;
using Nobara.ResourceCompiler;
using Nobara.ResourceCompiler.Manifests;

namespace Nobara.Cli.Running;

/// <summary>What <c>nobara run</c> starts, and how.</summary>
internal sealed class RunOptions
{
    /// <summary>Gets the names of the targets, in the order to start them.</summary>
    public required IReadOnlyList<string> Targets { get; init; }

    /// <summary>Gets whether the targets are used as they are, never built.</summary>
    public bool NoBuild { get; init; }

    /// <summary>Gets whether every target is built, even when up to date.</summary>
    public bool Rebuild { get; init; }

    /// <summary>Gets the data folder, relative to the folder of the game; <c>out/run/&lt;target&gt;/</c> when <see langword="null"/>.</summary>
    public string? Data { get; init; }

    /// <summary>Gets whether the logo is left out.</summary>
    public bool NoLogo { get; init; }

    /// <summary>Gets the arguments of the game.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>Gets the folder the processes run in.</summary>
    public required string WorkingDirectory { get; init; }
}

/// <summary>
/// <c>nobara run &lt;target&gt;…</c>: builds targets for development when they
/// are out of date, starts them with hot reload and a data folder that builds
/// do not touch, and waits for all of them to end.
/// </summary>
internal static class RunCommand
{
    /// <summary>The folder of <c>out/</c> that holds the data of each target.</summary>
    private const string DataFolder = "run";

    private const string Logo = """

                 _
         ___ ___| |_ ___ ___ ___
        |   | . | . | .'|  _| .'|
        |_|_|___|___|__,|_| |__,|

        """;

    /// <summary>Runs the command.</summary>
    /// <returns>The exit code of the tool.</returns>
    public static int Run(string directory, RunOptions options, Reporter reporter)
    {
        if (options.Targets.Count > 1 && (options.Data is not null || options.Arguments.Count > 0))
        {
            reporter.Error($"{(options.Data is not null ? "--data" : "arguments after --")} can be given with one target only.");
            return CommandLine.Usage;
        }

        var diagnostics = new DiagnosticBag();
        GameFiles? files = GameFiles.Read(directory, engine: true, build: true, diagnostics);
        reporter.Report(diagnostics.Items);
        if (files is null)
        {
            return options.Targets.Count == 0 ? CommandLine.Usage : CommandLine.Failure;
        }

        if (Select(files, options.Targets, reporter) is not { } targets)
        {
            return CommandLine.Usage;
        }

        if (!options.NoLogo)
        {
            reporter.Info(Logo);
        }

        // Such a target is installed in out/run/, which its builds empty: the worlds of every target would be lost.
        if (options.Data is null && files.Build!.Targets.Any(t => string.Equals(t.Name, DataFolder, StringComparison.OrdinalIgnoreCase)))
        {
            reporter.Error($"{files.Build.File}: a target named '{DataFolder}' is installed where nobara run keeps the data of the games: rename it, or use --data.");
            return CommandLine.Failure;
        }

        if (!OperatingSystem.IsWindows())
        {
            reporter.Error($"nobara run starts {TargetBuilder.SupportedPlatform} executables: it needs Windows.");
            return CommandLine.Failure;
        }

        return Prepare(files, targets, options, reporter) is { } executables && Start(files, targets, executables, options, reporter)
            ? CommandLine.Success
            : CommandLine.Failure;
    }

    private static List<BuildTarget>? Select(GameFiles files, IReadOnlyList<string> names, Reporter reporter)
    {
        string declared = string.Join(", ", files.Build!.Targets.Select(t => $"{t.Name} ({t.Side.ToString().ToLowerInvariant()})"));
        if (names.Count == 0)
        {
            reporter.Error($"nobara run needs a target; targets: {declared}");
            return null;
        }

        var targets = new List<BuildTarget>();
        foreach (string name in names)
        {
            BuildTarget? target = files.Build.Targets.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                reporter.Error($"{files.Build.File}: target '{name}' is not declared; targets: {declared}");
                return null;
            }

            if (targets.Contains(target))
            {
                reporter.Error($"target '{target.Name}' is given twice: its processes would share a data folder.");
                return null;
            }

            targets.Add(target);
        }

        return targets;
    }

    // Builds the targets that need it, all of them before any starts, and gives their executables.
    private static List<string>? Prepare(GameFiles files, List<BuildTarget> targets, RunOptions options, Reporter reporter)
    {
        Resolution? resolution = options.NoBuild ? new Resolution { Modules = [] } : GameGenerator.Generate(files, check: false, reporter);
        if (resolution is null)
        {
            return null;
        }

        var builder = new TargetBuilder(files, resolution, reporter) { Development = true };
        var executables = new List<string>();
        foreach (BuildTarget target in targets)
        {
            string executable = Path.Combine(builder.InstallDirectory(target), builder.ExecutableName(target) + ".exe");
            if (!options.NoBuild && (options.Rebuild || !builder.IsUpToDate(target)))
            {
                // A build empties the folder of the target: refuse before it deletes half of a running game.
                if (IsRunning(executable))
                {
                    reporter.Error($"target '{target.Name}' is out of date and still running: stop it first, or use --no-build.");
                    return null;
                }

                if (!builder.Build(target.Name))
                {
                    return null;
                }
            }

            if (!File.Exists(executable))
            {
                reporter.Error($"{executable} does not exist: build target '{target.Name}' first.");
                return null;
            }

            executables.Add(executable);
        }

        return executables;
    }

    // Windows does not open the executable of a running process for writing.
    private static bool IsRunning(string executable)
    {
        if (!File.Exists(executable))
        {
            return false;
        }

        try
        {
            using var file = new FileStream(executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    // Starts the processes and waits for all of them; true when each ended with the exit code 0.
    private static bool Start(GameFiles files, List<BuildTarget> targets, List<string> executables, RunOptions options, Reporter reporter)
    {
        using var job = new ProcessJob();
        int interrupts = 0;
        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            // The console sends Ctrl+C to the games too, which stop cleanly: the tool waits for them.
            e.Cancel = true;
            if (Interlocked.Increment(ref interrupts) > 1)
            {
                job.Kill();
            }
        }

        var running = new List<RunningTarget>();
        Console.CancelKeyPress += OnCancel;
        try
        {
            bool several = targets.Count > 1;
            for (int i = 0; i < targets.Count && Volatile.Read(ref interrupts) == 0; i++)
            {
                string data = options.Data is null
                    ? Path.Combine(files.Root, "out", DataFolder, targets[i].Name)
                    : Path.GetFullPath(options.Data, files.Root);
                try
                {
                    running.Add(RunningTarget.Start(targets[i].Name, executables[i], data, ["--hot-reload", "--data", data, .. options.Arguments], options.WorkingDirectory, job, reporter, prefixed: several));
                }
                catch (Win32Exception exception)
                {
                    reporter.Error($"target '{targets[i].Name}' cannot be started: {exception.Message}");
                    return false;
                }
            }

            bool success = running.Count == targets.Count;
            foreach (BuildTarget target in targets.Skip(running.Count))
            {
                reporter.Error($"target '{target.Name}' was not started: the command was interrupted.");
            }

            var pending = new List<RunningTarget>(running);
            while (pending.Count > 0)
            {
                RunningTarget ended = pending[Task.WaitAny([.. pending.Select(p => p.Ended)])];
                pending.Remove(ended);
                ended.DrainOutput();
                success &= Report(ended, Volatile.Read(ref interrupts) > 1, several, reporter);
            }

            return success;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
            foreach (RunningTarget target in running)
            {
                target.Dispose();
            }
        }
    }

    private static bool Report(RunningTarget ended, bool killed, bool several, Reporter reporter)
    {
        if (ended.ExitCode == 0)
        {
            if (several)
            {
                reporter.Info($"Target '{ended.Name}' ended.");
            }

            return true;
        }

        string crash = string.Concat(ended.NewCrashReports.Select(r => $"; crash report: {r}"));
        reporter.Error($"target '{ended.Name}' {(killed ? "was killed" : $"ended with exit code {ended.ExitCode}")}{crash}");
        return false;
    }
}
