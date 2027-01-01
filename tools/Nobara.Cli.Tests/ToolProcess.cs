// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Nobara.Cli.Tests;

/// <summary>The tool in a process and a console of its own, which a test interrupts with Ctrl+C.</summary>
internal static partial class ToolProcess
{
    /// <summary>Starts the tool in a folder.</summary>
    public static RunningGame Start(string directory, IEnumerable<(string Name, string Value)> environment, params string[] args)
    {
        // A test runner started in the background may ignore Ctrl+C, and its children inherit that.
        SetConsoleCtrlHandler(IntPtr.Zero, false);
        return new RunningGame("dotnet", [typeof(CommandLine).Assembly.Location, .. args], directory, environment);
    }

    /// <summary>Presses Ctrl+C in the console of a process.</summary>
    public static void Interrupt(RunningGame tool)
    {
        using Process sender = Process.Start(new ProcessStartInfo(Path.Combine(FakeGameFolder, "FakeGame.exe"), ["--interrupt", tool.Id.ToString(CultureInfo.InvariantCulture)]) { CreateNoWindow = true })!;
        Assert.True(sender.WaitForExit(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, sender.ExitCode);
    }

    /// <summary>Gets the build output of the stand-in for a game.</summary>
    public static string FakeGameFolder { get; } = Path.Combine(EngineFeed.Repository, "tools", "Nobara.Cli.Tests", "FakeGame", "bin", EngineFeed.BuildConfiguration, "net10.0");

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleCtrlHandler(IntPtr handler, [MarshalAs(UnmanagedType.Bool)] bool add);
}
