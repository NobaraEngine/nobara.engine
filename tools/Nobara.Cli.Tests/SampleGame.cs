// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Nobara.Cli.Tests;

/// <summary>A copy of the sample game of <c>SampleGame/</c>, which the tool builds.</summary>
internal sealed class SampleGameCopy : IDisposable
{
    public SampleGameCopy()
    {
        Root = Path.Combine(Path.GetTempPath(), "nobara-cli-tests", "game-" + Guid.NewGuid().ToString("N"));
        Copy(Path.Combine(AppContext.BaseDirectory, "SampleGame"), Root);
        File.WriteAllText(Path.Combine(Root, "NuGet.config"), EngineFeed.NuGetConfig());
    }

    public string Root { get; }

    public string Path_(string relative) => Path.Combine(Root, relative);

    /// <summary>Runs the tool in the game.</summary>
    public CliResult Run(params string[] args) => GameFolder.RunIn(Root, args);

    /// <summary>Starts an executable of the built game and reads its output.</summary>
    public static RunningGame Start(string executable, params string[] args) => new(executable, args);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A build node may still hold a file; the scratch folder is disposable.
        }
    }

    public static void Copy(string source, string target)
    {
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }
}

/// <summary>A process of the built game whose output is collected line by line.</summary>
internal sealed class RunningGame : IDisposable
{
    private readonly Process _process;
    private readonly ConcurrentQueue<string> _lines = new();

    public RunningGame(string executable, string[] args)
        : this(executable, args, Path.GetDirectoryName(executable)!, [])
    {
    }

    /// <summary>Starts an executable in a folder, with variables and a console of its own, without a window.</summary>
    public RunningGame(string executable, string[] args, string workingDirectory, IEnumerable<(string Name, string Value)> environment)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        _process = new Process { StartInfo = start };
        _process.OutputDataReceived += (_, e) => Add(e.Data);
        _process.ErrorDataReceived += (_, e) => Add(e.Data);
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public int Id => _process.Id;

    public string Output => string.Join(Environment.NewLine, _lines);

    /// <summary>Waits until a line contains a text.</summary>
    public void WaitFor(string text, TimeSpan timeout) => WaitFor(l => l.Contains(text, StringComparison.Ordinal), $"contains '{text}'", timeout);

    /// <summary>Waits until a line matches a regular expression.</summary>
    public void WaitForMatch(string pattern, TimeSpan timeout) => WaitFor(l => Regex.IsMatch(l, pattern), $"matches '{pattern}'", timeout);

    /// <summary>Closes the standard input of the process.</summary>
    public void CloseInput() => _process.StandardInput.Close();

    /// <summary>Waits for the process to end and returns its exit code.</summary>
    public int Exit(TimeSpan timeout)
    {
        Assert.True(_process.WaitForExit(timeout), $"The game did not stop:{Environment.NewLine}{Output}");
        _process.WaitForExit();
        return _process.ExitCode;
    }

    /// <summary>Kills the process alone, not its children.</summary>
    public void Kill() => _process.Kill();

    public void Dispose()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }

        _process.Dispose();
    }

    private void WaitFor(Func<string, bool> condition, string description, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (!_lines.Any(condition))
        {
            Assert.True(watch.Elapsed < timeout && !_process.HasExited, $"No output line {description}:{Environment.NewLine}{Output}");
            Thread.Sleep(50);
        }
    }

    private void Add(string? line)
    {
        if (line is not null)
        {
            _lines.Enqueue(line);
        }
    }
}
