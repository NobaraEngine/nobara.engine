// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;
using Nobara.Cli.Testing;
using F = Nobara.Formats;

namespace Nobara.Cli.Tests;

/// <summary>A game with a local module, a module of an engine clone, and a module of another repository, each with unit tests.</summary>
public sealed class ScopesGame : IDisposable
{
    public ScopesGame()
    {
        UnitTestGames.Configure(Folder);
        Folder.Write("engine/src/Core/Nobara.Core/Nobara.Core.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        Folder.Module("engine/src/nEvent/Nobara.Event", "nobara.event", level: "platform");
        Folder.Write("kit/repository.nobara", """<NobaraRepository format="1"><Name>Example Kit</Name><Engine path="../engine" /></NobaraRepository>""");
        Folder.Module("kit/src/Bell/Example.Bell", "example.bell");
        Folder.Module("game/src/Example.Mobs", "example.mobs");
        Folder.Write("game/project.nobara", """
            <NobaraProject format="1"><Id>example.game</Id><Name>Example Game</Name><Version>0.1.0</Version>
              <Modules>
                <Local path="src/Example.Mobs" />
                <Package id="nobara.event" version="^1.0" />
                <Package id="example.bell" version="^1.0" />
              </Modules>
              <Overrides>
                <Project id="nobara.event" path="../engine/src/nEvent/Nobara.Event" />
                <Project id="example.bell" path="../kit/src/Bell/Example.Bell" />
              </Overrides>
            </NobaraProject>
            """);
        Folder.Write("game/engine.nobara", """<NobaraEngine format="1" />""");
        Folder.Write("game/build.nobara", UnitTestGames.BuildFile);
        const string Passing = "[Fact] public void Works() { }";
        UnitTestGames.Tests(Folder, "engine/src/nEvent/Nobara.Event.Tests", Passing);
        UnitTestGames.Tests(Folder, "kit/src/Bell/Example.Bell.Tests", Passing);
        UnitTestGames.Tests(Folder, "game/src/Example.Mobs.Tests", Passing);
        Folder.Write("game/scenarios/refused/scenario.nobara", UnitTestGames.PassingScenario);

        // Builds every project once: the tests of this class then run with --no-build.
        Built = Run("--all");
    }

    internal GameFolder Folder { get; } = new();

    internal CliResult Built { get; }

    internal CliResult Run(params string[] args) => GameFolder.RunIn(Path.Combine(Folder.Root, "game"), ["test", .. args]);

    public void Dispose() => Folder.Dispose();
}

/// <summary>Which unit tests and scenarios each selection of <c>nobara test</c> runs.</summary>
[Collection(UnitTestGames.Collection)]
public sealed class UnitTestScopeTests(ScopesGame game) : IClassFixture<ScopesGame>
{
    private const string Mobs = "Example.Mobs.Tests";
    private const string Bell = "Example.Bell.Tests";
    private const string Event = "Nobara.Event.Tests";
    private const string Scenario = "refused";

    [Theory]
    [InlineData("", Mobs, Scenario)]
    [InlineData("--game", Mobs, Scenario)]
    [InlineData("--engine", Event)]
    [InlineData("--deps", Bell)]
    [InlineData("--game --engine", Mobs, Event, Scenario)]
    [InlineData("--engine --deps", Bell, Event)]
    [InlineData("--unit-tests", Mobs)]
    [InlineData("--unit-tests --all", Bell, Mobs, Event)]
    [InlineData("--filter FullyQualifiedName~Works", Mobs)]
    [InlineData("--scenarios", Scenario)]
    [InlineData("refused", Scenario)]
    public void Runs_what_is_selected_and_nothing_else(string options, params string[] expected)
    {
        Assert.True(game.Built.ExitCode == 0, game.Built.ToString());

        CliResult result = game.Run(["--no-build", .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);

        Assert.True(result.ExitCode == 0, result.ToString());
        Assert.Equal(expected, UnitTestGames.Report(game.Folder, "game").Select(r => r.GetProperty("name").GetString()!));
        Assert.Contains($"{expected.Length} passed, 0 failed, 0 skipped in", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Runs_everything_with_all_and_tells_where_each_module_comes_from()
    {
        Assert.True(game.Built.ExitCode == 0, game.Built.ToString());

        CliResult result = game.Run("--no-build", "--all");

        Assert.True(result.ExitCode == 0, result.ToString());
        Assert.Contains("3 projects of unit tests, 1 scenarios:", result.Output, StringComparison.Ordinal);
        Assert.Equal(
            ["example.bell deps", "example.mobs game", "nobara.event engine"],
            UnitTestGames.Report(game.Folder, "game").Where(r => r.GetProperty("kind").GetString() == "unit-tests").Select(r => $"{r.GetProperty("module").GetString()} {r.GetProperty("scope").GetString()}"));
    }

    [Theory]
    [InlineData("refused --engine")]
    [InlineData("refused --game")]
    [InlineData("refused --unit-tests")]
    [InlineData("refused --filter FullyQualifiedName~Works")]
    [InlineData("--scenarios --unit-tests")]
    [InlineData("--scenarios --all")]
    [InlineData("--filter")]
    public void Refuses_selections_that_contradict_each_other(string options)
    {
        Assert.Equal(2, game.Run(options.Split(' ')).ExitCode);
        Assert.Equal(2, GameFolder.RunIn(game.Folder.Root, "build", "--engine").ExitCode);
    }

    [Fact]
    public void Tells_the_modules_of_packages_apart()
    {
        var at = new F.ModuleManifest { Id = "example.packed", Version = "1.0.0", Level = F.Level.Game, Side = F.Side.Both };
        var module = new ResolvedModule { Manifest = ModuleResolver.FromCompiled(at, "Example.Packed.dll"), Origin = ModuleOrigin.Package, AssemblyFile = "Example.Packed.dll" };
        var resolution = new Resolution { Modules = [module] };

        Assert.Equal(["example.packed"], UnitTestDiscovery.Find(resolution, UnitTestScope.Dependencies).Packages);
        Assert.Empty(UnitTestDiscovery.Find(resolution, UnitTestScope.Game | UnitTestScope.Engine).Packages);
    }
}

/// <summary>A game whose projects of unit tests end in every way, with a scenario that passes.</summary>
public sealed class OutcomesGame : IDisposable
{
    public OutcomesGame()
    {
        UnitTestGames.Configure(Folder);
        string[] modules = ["Example.Broken", "Example.Crashing", "Example.Empty", "Example.Failing", "Example.Mixed", "Example.Rendering", "Example.Untested"];
        Folder.Project(string.Concat(modules.Select(m => $"""<Local path="src/{m}" />"""))).Engine().Build();
        foreach (string module in modules)
        {
            Folder.Module($"src/{module}", module);
        }

        UnitTestGames.Tests(Folder, "src/Example.Broken.Tests", "[Fact] public void Works() { int number = \"text\"; }");
        UnitTestGames.Tests(Folder, "src/Example.Crashing.Tests", "[Fact] public void Adds() => Assert.Equal(4, 2 + 3);\n}\npublic class ZLastTests {\n[Fact] public void Crashes() { System.Threading.Thread.Sleep(3000); System.Environment.FailFast(\"the host is gone\"); }");
        UnitTestGames.Tests(Folder, "src/Example.Empty.Tests", string.Empty);
        UnitTestGames.Tests(Folder, "src/Example.Failing.Tests", "[Fact] public void Works() { }\n[Fact] public void Adds() => Assert.Equal(4, 2 + 3);");
        UnitTestGames.Tests(Folder, "src/Example.Mixed.Tests", "[Fact] public void Works() { }\n[Fact(Skip = \"later\")] public void Waits() { }\n[Fact, Trait(\"Category\", \"GPU\")] public void Draws() { }");
        UnitTestGames.Tests(Folder, "src/Example.Rendering.Tests", "[Fact, Trait(\"Category\", \"GPU\")] public void Draws() { }");
        Folder.Write("scenarios/refused/scenario.nobara", UnitTestGames.PassingScenario);
        Built = Folder.Run("test");
        Results = UnitTestGames.Report(Folder, ".");
    }

    internal GameFolder Folder { get; } = new();

    internal CliResult Built { get; }

    internal IReadOnlyList<JsonElement> Results { get; }

    public void Dispose() => Folder.Dispose();
}

/// <summary>How each outcome of a project of unit tests is told, and what it makes of the command.</summary>
[Collection(UnitTestGames.Collection)]
public sealed class UnitTestOutcomeTests(OutcomesGame game) : IClassFixture<OutcomesGame>
{
    private JsonElement Result(string name) => game.Results.Single(r => r.GetProperty("name").GetString() == name);

    private string Failures(string name) => string.Join('\n', Result(name).GetProperty("failures").EnumerateArray().Select(f => f.GetString()));

    [Fact]
    public void Fails_when_unit_tests_fail_and_runs_the_scenarios_all_the_same()
    {
        Assert.Equal(1, game.Built.ExitCode);
        Assert.Contains("PASS refused", game.Built.Output, StringComparison.Ordinal);
        Assert.Contains("3 passed, 4 failed, 0 skipped in", game.Built.Output, StringComparison.Ordinal);
        Assert.Contains("error: unit tests failed: Example.Broken.Tests, Example.Crashing.Tests, Example.Empty.Tests, Example.Failing.Tests", game.Built.Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("scenarios failed", game.Built.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Gives_the_name_the_message_and_the_place_of_a_failed_test()
    {
        JsonElement result = Result("Example.Failing.Tests");
        JsonElement test = Assert.Single(result.GetProperty("failedTests").EnumerateArray());

        Assert.Equal("Example.Tests.SampleTests.Adds", test.GetProperty("name").GetString());
        Assert.Contains("Expected: 4", test.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("SampleTests.cs", test.GetProperty("file").GetString(), StringComparison.Ordinal);
        Assert.Equal(7, test.GetProperty("line").GetInt32());
        Assert.Equal(1, result.GetProperty("tests").GetProperty("passed").GetInt32());
        Assert.Equal(1, result.GetProperty("tests").GetProperty("failed").GetInt32());
        Assert.Contains("SampleTests.cs:7)", game.Built.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(Assert.Single(result.GetProperty("resultFiles").EnumerateArray()).GetString()));
    }

    [Fact]
    public void Names_a_project_that_does_not_compile_or_has_no_test_or_crashes()
    {
        Assert.Contains("Example.Broken.Tests does not build", Failures("Example.Broken.Tests"), StringComparison.Ordinal);
        Assert.Contains("SampleTests.cs(6,", Failures("Example.Broken.Tests"), StringComparison.Ordinal);
        Assert.Contains("CS0029", Failures("Example.Broken.Tests"), StringComparison.Ordinal);
        Assert.Contains("Example.Empty.Tests has no test", Failures("Example.Empty.Tests"), StringComparison.Ordinal);
        Assert.Contains("dotnet test ended with exit code 1", Failures("Example.Crashing.Tests"), StringComparison.Ordinal);
    }

    [Fact]
    public void Leaves_out_the_category_of_a_missing_capability_whatever_its_case()
    {
        CliResult result = game.Folder.Run("test", "--no-build", "--unit-tests", "--without", "gpu,timing");

        Assert.Contains("SKIP Example.Rendering.Tests: needs gpu or timing", result.Output, StringComparison.Ordinal);
        Assert.Contains("PASS Example.Mixed.Tests: 1 passed, 0 failed, 1 skipped, 1 left out by --without", result.Output, StringComparison.Ordinal);

        // An empty project stays a failure: nothing was left out of it.
        Assert.Contains("FAIL Example.Empty.Tests", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("PASS refused", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Filters_the_unit_tests()
    {
        CliResult some = game.Folder.Run("test", "--no-build", "--filter", "FullyQualifiedName~Draws|FullyQualifiedName~Waits", "--without", "gpu");
        Assert.Contains("PASS Example.Mixed.Tests: 0 passed, 0 failed, 1 skipped, 1 left out", some.Output, StringComparison.Ordinal);
        Assert.Contains("SKIP Example.Failing.Tests: no test matches the filter", some.Output, StringComparison.Ordinal);
        Assert.Contains("SKIP Example.Rendering.Tests: needs gpu", some.Output, StringComparison.Ordinal);
    }
}

/// <summary>Games with unit tests only, or with a scenario that fails.</summary>
[Collection(UnitTestGames.Collection)]
public sealed class UnitTestCommandTests : IDisposable
{
    private readonly GameFolder _game = new();

    public UnitTestCommandTests()
    {
        UnitTestGames.Configure(_game);
        _game.Project("""<Local path="src/Example.Mobs" />""").Engine().Build().Module("src/Example.Mobs", "Example.Mobs");
    }

    public void Dispose() => _game.Dispose();

    [Fact]
    public void Runs_without_scenarios_then_fails_when_a_scenario_does_or_when_nothing_matches()
    {
        UnitTestGames.Tests(_game, "src/Example.Mobs.Tests", "[Fact] public void Works() { }");
        CliResult alone = _game.Run("test", "--rebuild");
        Assert.True(alone.ExitCode == 0, alone.ToString());
        Assert.Contains("PASS Example.Mobs.Tests: 1 passed", alone.Output, StringComparison.Ordinal);

        // Up to date, the assembly stays as it is; --rebuild writes it again.
        string assembly = Path.Combine(_game.Root, "src/Example.Mobs.Tests/obj/Debug/net10.0/Example.Mobs.Tests.dll");
        DateTime built = File.GetLastWriteTimeUtc(assembly);
        Assert.Equal(0, _game.Run("test").ExitCode);
        Assert.Equal(built, File.GetLastWriteTimeUtc(assembly));
        Assert.Equal(0, _game.Run("test", "--rebuild").ExitCode);
        Assert.NotEqual(built, File.GetLastWriteTimeUtc(assembly));

        CliResult unmatched = _game.Run("test", "--no-build", "--filter", "FullyQualifiedName~Typo");
        Assert.Equal(1, unmatched.ExitCode);
        Assert.Contains("no unit test matches the filter 'FullyQualifiedName~Typo'", unmatched.Errors, StringComparison.Ordinal);

        _game.Write("scenarios/wrong/scenario.nobara", """<NobaraScenario format="1"><Build target="missing" /></NobaraScenario>""");
        CliResult both = _game.Run("test", "--no-build");
        Assert.Equal(1, both.ExitCode);
        Assert.Contains("PASS Example.Mobs.Tests", both.Output, StringComparison.Ordinal);
        Assert.Contains("error: scenarios failed: wrong", both.Errors, StringComparison.Ordinal);

        _game.Write("scenarios/unit-tests/scenario.nobara", UnitTestGames.PassingScenario);
        Assert.Contains("the scenario 'unit-tests' would write its results over", _game.Run("test", "--no-build").Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Fails_when_the_unit_tests_were_never_built()
    {
        UnitTestGames.Tests(_game, "src/Example.Mobs.Tests", "[Fact] public void Works() { }");

        CliResult result = _game.Run("test", "--no-build", "--filter", "FullyQualifiedName~Works");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("FAIL Example.Mobs.Tests", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Stops_before_the_scenarios_when_the_game_cannot_be_generated()
    {
        UnitTestGames.Tests(_game, "src/Example.Mobs.Tests", "[Fact] public void Works() { }");
        _game.Project("""<Local path="src/Example.Mobs" /><Local path="src/Example.Gone" />""");
        _game.Write("scenarios/refused/scenario.nobara", UnitTestGames.PassingScenario);

        CliResult result = _game.Run("test");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("NRC200", result.Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("refused", result.Output, StringComparison.Ordinal);
        Assert.Equal(0, _game.Run("test", "--scenarios").ExitCode);
    }

    [Fact]
    public void Fails_when_there_is_nothing_to_run()
    {
        CliResult result = _game.Run("test");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("no scenario in", result.Errors, StringComparison.Ordinal);
        Assert.Contains("No unit tests: no selected module", result.Errors, StringComparison.Ordinal);

        Assert.Contains("error: no unit tests:", _game.Run("test", "--unit-tests").Errors, StringComparison.Ordinal);
        Assert.DoesNotContain("unit tests", _game.Run("test", "--scenarios").Errors, StringComparison.Ordinal);
    }
}

/// <summary>Writes projects of unit tests in a scratch game.</summary>
internal static class UnitTestGames
{
    /// <summary>The classes that build and run unit tests, one at a time: each starts several processes.</summary>
    public const string Collection = "Unit test runs";

    public const string BuildFile = """<NobaraBuild format="1"><Target name="server"><Platform>win-x64</Platform><Side>server</Side></Target></NobaraBuild>""";

    /// <summary>A scenario that passes without building a game: the build it checks is refused.</summary>
    public const string PassingScenario = """<NobaraScenario format="1"><Build target="missing" exitCode="1" /></NobaraScenario>""";

    /// <summary>Writes the package sources: the cache of the machine first, as the tests use one of their own.</summary>
    public static void Configure(GameFolder folder) => folder.Write("NuGet.config", $"""
        <configuration>
          <packageSources>
            <clear />
            <add key="machine" value="{EngineFeed.MachinePackages}" />
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
          </packageSources>
        </configuration>
        """);

    /// <summary>Writes a project of unit tests that references no module, so that it builds fast.</summary>
    public static void Tests(GameFolder folder, string path, string body)
    {
        folder.Write($"{path}/{Path.GetFileName(path)}.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <IsPackable>false</IsPackable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
              </ItemGroup>
            </Project>
            """);
        folder.Write($"{path}/SampleTests.cs", $"using Xunit;\n\nnamespace Example.Tests;\n\npublic class SampleTests {{\n{body}\n}}\n");
    }

    /// <summary>Reads the results of the report of a game.</summary>
    public static IReadOnlyList<JsonElement> Report(GameFolder folder, string game)
    {
        using JsonDocument report = JsonDocument.Parse(folder.Read(Path.Combine(game, "out", "test", "report.json")));
        Assert.Equal(1, report.RootElement.GetProperty("format").GetInt32());
        return report.RootElement.GetProperty("results").EnumerateArray().Select(r => r.Clone()).ToList();
    }
}
