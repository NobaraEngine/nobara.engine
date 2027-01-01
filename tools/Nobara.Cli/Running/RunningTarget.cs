// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using Nobara.Cli.Testing;

namespace Nobara.Cli.Running;

/// <summary>A target started by <c>nobara run</c>.</summary>
internal sealed class RunningTarget : IDisposable
{
    private readonly Process _process;
    private readonly string _data;
    private readonly HashSet<string> _crashesBefore;
    private readonly List<Thread> _readers = [];

    private RunningTarget(string name, Process process, string data)
    {
        Name = name;
        _process = process;
        _data = data;
        _crashesBefore = ScenarioRunner.CrashReports(data).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Gets the name of the target.</summary>
    public string Name { get; }

    /// <summary>Gets a task that completes when the process ends.</summary>
    public Task Ended { get; private set; } = Task.CompletedTask;

    /// <summary>Gets the exit code of the ended process.</summary>
    public int ExitCode => _process.ExitCode;

    /// <summary>Gets the crash reports written since the start.</summary>
    public IEnumerable<string> NewCrashReports => ScenarioRunner.CrashReports(_data).Where(r => !_crashesBefore.Contains(r));

    /// <summary>Starts the executable of a target.</summary>
    /// <param name="name">The name of the target.</param>
    /// <param name="executable">The executable.</param>
    /// <param name="data">The data folder of the process.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="workingDirectory">The folder the process runs in.</param>
    /// <param name="job">Receives the process.</param>
    /// <param name="reporter">Receives the problems, and the output when it is prefixed.</param>
    /// <param name="prefixed">Whether each line of output is written after the name of the target, rather than by the process to the console.</param>
    /// <exception cref="System.ComponentModel.Win32Exception">The executable cannot be started.</exception>
    public static RunningTarget Start(string name, string executable, string data, IEnumerable<string> arguments, string workingDirectory, ProcessJob job, Reporter reporter, bool prefixed)
    {
        // Several processes cannot share the input of the console: each gets an input of its own, open and silent.
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = prefixed,
            RedirectStandardOutput = prefixed,
            RedirectStandardError = prefixed,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var target = new RunningTarget(name, new Process { StartInfo = start }, data);
        try
        {
            target._process.Start();
        }
        catch
        {
            target.Dispose();
            throw;
        }

        if (!job.Add(target._process))
        {
            reporter.Warning($"'{name}' may keep running if the tool is killed: it cannot join the job of the tool.");
        }

        if (prefixed)
        {
            target.Read(target._process.StandardOutput, reporter.Raw);
            target.Read(target._process.StandardError, reporter.RawError);
        }

        target.Ended = target._process.WaitForExitAsync();
        return target;
    }

    /// <summary>Waits for the output of the ended process to be written.</summary>
    public void DrainOutput()
    {
        foreach (Thread reader in _readers)
        {
            reader.Join(TimeSpan.FromSeconds(10));
        }
    }

    public void Dispose() => _process.Dispose();

    // A thread for each stream: a game blocks when its pipe is full, so the readers do not wait for the thread pool.
    private void Read(StreamReader reader, Action<string> write)
    {
        var thread = new Thread(() =>
        {
            while (reader.ReadLine() is { } line)
            {
                write($"[{Name}] {line}");
            }
        })
        {
            IsBackground = true,
            Name = $"{Name} output",
        };
        _readers.Add(thread);
        thread.Start();
    }
}
