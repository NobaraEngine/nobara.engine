// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Nobara.ResourceCompiler;

namespace Nobara.Cli.Tests;

/// <summary>
/// <c>nobara run</c> on a game whose executables are a stand-in: what it
/// refuses, what it gives to the processes, how it stops them, and its exit
/// codes, without building a game.
/// </summary>
public sealed class RunCommandTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private readonly GameFolder _game = new();

    public RunCommandTests()
    {
        _game.Project("""<Local path="src/Example.Mobs" />""").Engine().Build();
        _game.Module("src/Example.Mobs", "Example.Mobs");
        TestCommandTests.InstallFake(_game, "client", "Example Game.exe");
        TestCommandTests.InstallFake(_game, "server", "Example GameServer.exe");
    }

    public void Dispose() => _game.Dispose();

    [Fact]
    public void Lists_the_targets_when_none_is_given()
    {
        CliResult result = _game.Run("run");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("nobara run needs a target; targets: client (client), server (server)", result.Errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("target 'nope' is not declared; targets: client (client), server (server)", "run", "nope")]
    [InlineData("target 'client' is given twice", "run", "client", "Client")]
    [InlineData("--data can be given with one target only", "run", "client", "server", "--data", "here")]
    [InlineData("arguments after -- can be given with one target only", "run", "client", "server", "--", "--profile")]
    [InlineData("--data needs a folder", "run", "client", "--data")]
    [InlineData("--data applies to 'run' only", "test", "--data", "here")]
    [InlineData("--nologo applies to 'run' only", "build", "--nologo")]
    [InlineData("--no-build and --rebuild apply to 'run' and 'test' only", "build", "--rebuild")]
    [InlineData("--no-build and --rebuild cannot be used together", "run", "client", "--no-build", "--rebuild")]
    [InlineData("--without and --report apply to 'test' only", "run", "client", "--without", "gpu")]
    [InlineData("unknown option '--'", "build", "--", "client")]
    public void Refuses_a_command_line_it_cannot_understand(string problem, params string[] args)
    {
        CliResult result = _game.Run(args);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(problem, result.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Gives_the_console_the_folder_and_the_arguments_to_a_single_target()
    {
        string elsewhere = Directory.CreateDirectory(Path.Combine(_game.Root, "elsewhere")).FullName;

        using RunningGame tool = ToolProcess.Start(elsewhere, [("FAKE_DIRECTORY", "1"), ("FAKE_SETTINGS", "1")], "-C", _game.Root, "run", "server", "--no-build", "--", "--profile", "--check", "-h");

        Assert.True(tool.Exit(Timeout) == 0, tool.Output);
        Assert.Contains("started with --hot-reload --data --profile --check -h", tool.Output, StringComparison.Ordinal);
        Assert.Contains("directory " + elsewhere, tool.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("[server]", tool.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("out/run/server")]
    [InlineData("saves", "--data", "saves")]
    public void Keeps_the_data_of_the_game_in_a_folder_of_its_own(string folder, params string[] args)
    {
        _game.Write(folder + "/config/settings.xml", "<Settings />");

        using RunningGame tool = ToolProcess.Start(_game.Root, [("FAKE_SETTINGS", "1")], ["run", "server", "--no-build", .. args]);

        Assert.True(tool.Exit(Timeout) == 0, tool.Output);
        Assert.Contains("settings: <Settings />", tool.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Prefixes_the_output_of_several_targets_and_waits_for_all_of_them()
    {
        using RunningGame tool = ToolProcess.Start(_game.Root, [("FAKE_LINES_CLIENT", "drawing"), ("FAKE_LINES_SERVER", "!listening"), ("FAKE_WAIT_SERVER", "cancel")], "run", "server", "client", "--no-build");

        // The client ends first, and the server keeps running.
        tool.WaitFor("Target 'client' ended.", Timeout);
        tool.WaitFor("waiting", Timeout);
        ToolProcess.Interrupt(tool);

        Assert.True(tool.Exit(Timeout) == 0, tool.Output);
        Assert.Matches(@"\[client\] .* drawing", tool.Output);
        Assert.Matches(@"\[server\] .* listening", tool.Output);
        Assert.Matches(@"\[server\] .* Ctrl\+C: stopping", tool.Output);
        Assert.Contains("Target 'server' ended.", tool.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Fails_when_a_process_fails_and_names_its_crash_report()
    {
        string old = _game.Write("out/run/server/logs/crash-1-server.txt", "an old crash");

        using RunningGame tool = ToolProcess.Start(_game.Root, [("FAKE_EXIT_SERVER", "3"), ("FAKE_CRASH_REPORT_SERVER", "1")], "run", "client", "server", "--no-build");

        Assert.Equal(1, tool.Exit(Timeout));
        Assert.Matches(@"error: target 'server' ended with exit code 3; crash report: .*crash-\d+-server\.txt", tool.Output);
        Assert.DoesNotContain(old, tool.Output, StringComparison.Ordinal);
        Assert.Contains("Target 'client' ended.", tool.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Fails_when_the_executable_is_missing()
    {
        File.Delete(Path.Combine(_game.Root, "out", "server", "Example GameServer.exe"));

        CliResult result = _game.Run("run", "client", "server", "--no-build");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Example GameServer.exe does not exist: build target 'server' first.", result.Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("started with", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_to_build_a_target_that_is_running()
    {
        using RunningGame tool = ToolProcess.Start(_game.Root, [("FAKE_WAIT", "cancel")], "run", "server", "--no-build");
        tool.WaitFor("waiting", Timeout);

        CliResult result = _game.Run("run", "server");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("target 'server' is out of date and still running", result.Errors, StringComparison.Ordinal);
        Assert.True(_game.Exists("out/server/FakeGame.dll"));
    }

    [Fact]
    public void Shows_the_logo_unless_told_not_to()
    {
        const string LastLine = "|_|_|___|___|__,|_| |__,|";

        Assert.Contains(LastLine, _game.Run("run", "server", "--no-build").Output, StringComparison.Ordinal);
        Assert.DoesNotContain(LastLine, _game.Run("run", "server", "--no-build", "--nologo").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Starts_nothing_when_a_build_fails()
    {
        WriteLinuxServer();

        CliResult result = _game.Run("run", "server", "client");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("NCLI001", result.Errors, StringComparison.Ordinal);
        Assert.Contains("target 'server' was not built", result.Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("started with", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Builds_an_up_to_date_target_only_when_asked()
    {
        // The stand-in passes for a build of the target; a real build is refused for its platform.
        WriteLinuxServer();
        GameFiles files = GameFiles.Read(_game.Root, engine: true, build: true, new DiagnosticBag())!;
        Resolution resolution = GameGenerator.Generate(files, check: false, new Reporter(TextWriter.Null, TextWriter.Null))!;
        BuildStamp.Record(files, resolution, "server", development: true);

        CliResult upToDate = _game.Run("run", "server");
        CliResult rebuilt = _game.Run("run", "server", "--rebuild");

        Assert.True(upToDate.ExitCode == 0, upToDate.ToString());
        Assert.DoesNotContain("Building target", upToDate.Output, StringComparison.Ordinal);
        Assert.Equal(1, rebuilt.ExitCode);
        Assert.Contains("Building target 'server'", rebuilt.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_a_target_whose_builds_would_delete_the_data()
    {
        _game.Write("build.nobara", """<NobaraBuild format="1"><Target name="run"><Platform>win-x64</Platform><Side>server</Side></Target></NobaraBuild>""");

        CliResult result = _game.Run("run", "run", "--no-build");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("a target named 'run' is installed where nobara run keeps the data", result.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Stops_a_single_target_cleanly_on_the_first_interrupt()
    {
        using RunningGame tool = ToolProcess.Start(_game.Root, [("FAKE_WAIT", "cancel")], "run", "server", "--no-build");
        tool.WaitFor("waiting", Timeout);
        ToolProcess.Interrupt(tool);

        Assert.True(tool.Exit(Timeout) == 0, tool.Output);
        Assert.Contains("Ctrl+C: stopping", tool.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Kills_the_processes_and_their_children_on_a_second_interrupt()
    {
        using RunningGame tool = ToolProcess.Start(_game.Root, [("FAKE_CHILD", "1"), ("FAKE_WAIT", "stubborn")], "run", "server", "--no-build");
        tool.WaitFor("waiting", Timeout);
        int child = Child(tool);
        ToolProcess.Interrupt(tool);
        tool.WaitFor("Ctrl+C: ignored", Timeout);
        ToolProcess.Interrupt(tool);

        Assert.Equal(1, tool.Exit(Timeout));
        Assert.Contains("target 'server' was killed", tool.Output, StringComparison.Ordinal);
        AssertEnds(child);
    }

    [Fact]
    public void Leaves_no_process_behind_when_the_tool_is_killed()
    {
        using RunningGame tool = ToolProcess.Start(_game.Root, [("FAKE_CHILD", "1"), ("FAKE_WAIT", "stubborn")], "run", "client", "server", "--no-build");
        int[] children = [Child(tool, "[client] "), Child(tool, "[server] ")];
        tool.Kill();

        Assert.All(children, AssertEnds);
    }

    private void WriteLinuxServer() => _game.Write("build.nobara", """
        <NobaraBuild format="1">
          <Target name="client"><Platform>win-x64</Platform><Side>client</Side></Target>
          <Target name="server"><Platform>linux-x64</Platform><Side>server</Side></Target>
        </NobaraBuild>
        """);

    private static int Child(RunningGame tool, string prefix = "")
    {
        string pattern = "^" + Regex.Escape(prefix) + @"\S+ \S+ child (\d+)";
        tool.WaitForMatch(pattern, Timeout);
        return int.Parse(Regex.Match(tool.Output, pattern, RegexOptions.Multiline).Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static void AssertEnds(int id)
    {
        try
        {
            using Process process = Process.GetProcessById(id);
            Assert.True(process.WaitForExit(TimeSpan.FromSeconds(30)), $"The process {id} still runs.");
        }
        catch (ArgumentException)
        {
            // It ended already.
        }
    }
}
