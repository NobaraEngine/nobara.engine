// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Cli.Tests;

/// <summary>
/// A module repository cloned next to the engine: built, tested, then used by
/// a game, without any published package of the engine.
/// </summary>
/// <remarks>
/// The clone of the engine is a copy of the core, of nEvent, and of the tools:
/// the tests never write in the repository they come from, whose build output
/// other tests read. The copy has no module map, like a fresh clone.
/// </remarks>
public sealed class ModuleRepositoryEndToEndTests : IDisposable
{
    private readonly GameFolder _workspace = new();

    public ModuleRepositoryEndToEndTests()
    {
        foreach (string folder in new[] { "src/Core/Nobara.Core", "src/nEvent/Nobara.Event", "src/nEvent/Nobara.Event.Contracts", "tools/Nobara.Analyzers", "tools/Nobara.HotReload", "tools/Nobara.ResourceCompiler" })
        {
            CopySources(Path.Combine(EngineFeed.Repository, folder), Path.Combine(_workspace.Root, "engine", folder));
        }

        File.Copy(Path.Combine(EngineFeed.Repository, "Directory.Build.props"), Path.Combine(_workspace.Root, "engine", "Directory.Build.props"));

        // No feed holds the packages of the engine: only its SDK, packed from the clone.
        _workspace.Write("NuGet.config", $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="sdk" value="{Path.Combine(EngineFeed.Repository, "artifacts", "packages")}" />
                <add key="machine" value="{EngineFeed.MachinePackages}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="sdk"><package pattern="Nobara.*" /></packageSource>
                <packageSource key="machine"><package pattern="*" /></packageSource>
                <packageSource key="nuget.org"><package pattern="*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """);

        _workspace.Write("kit/repository.nobara", """
            <NobaraRepository format="1">
              <Name>Example Kit</Name>
              <Engine path="../engine" />
            </NobaraRepository>
            """);
        _workspace.Module("kit/src/Bell/Example.Bell", "Example.Bell", """<Dependencies><Module id="nobara.event" version="^1.0" /></Dependencies>""");
        _workspace.Write("kit/src/Bell/Example.Bell/BellModule.cs", """
            using Nobara.Core;
            using Nobara.Event;

            [assembly: ModuleEntry(typeof(Example.Bell.BellModule))]

            namespace Example.Bell;

            /// <summary>Rings on demand.</summary>
            public sealed class BellModule : IModule
            {
                /// <summary>Emits the event of the bell.</summary>
                public static void Ring(IEventBus bus, int times)
                {
                    var rung = new BellRung(times);
                    bus.Emit(ref rung);
                }
            }
            """);
        _workspace.Write("kit/src/Bell/Example.Bell.Contracts/Example.Bell.Contracts.csproj", "<Project Sdk=\"Nobara.Sdk/1.0.0\">\n</Project>\n");
        _workspace.Write("kit/src/Bell/Example.Bell.Contracts/BellRung.cs", """
            namespace Example.Bell;

            /// <summary>The bell rang.</summary>
            public readonly record struct BellRung(int Times);
            """);
        _workspace.Write("kit/src/Bell/Example.Bell.Tests/Example.Bell.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <IsPackable>false</IsPackable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
                <ProjectReference Include="../Example.Bell/Example.Bell.csproj" />
              </ItemGroup>
            </Project>
            """);
        _workspace.Write("kit/src/Bell/Example.Bell.Tests/BellTests.cs", """
            using Xunit;

            namespace Example.Bell.Tests;

            public class BellTests
            {
                [Fact]
                public void Counts() => Assert.Equal(3, new BellRung(3).Times);
            }
            """);
    }

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void Builds_and_tests_the_repository_then_a_game_that_uses_it()
    {
        string kit = Path.Combine(_workspace.Root, "kit");
        CliResult generated = GameFolder.RunIn(kit, "generate");
        Assert.True(generated.ExitCode == 0, generated.ToString());

        (int exit, string output) = EngineFeed.Dotnet(kit, "test", "Example Kit.slnx", "--nologo", "-nodeReuse:false");
        Assert.True(exit == 0, output);
        Assert.True(File.Exists(Path.Combine(kit, "src", "Bell", "Example.Bell", "bin", "Debug", "net10.0", "Nobara.Event.dll")), output);
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(kit, "src", "Bell", "Example.Bell.Tests", "bin"), "Example.Bell.Tests.dll", SearchOption.AllDirectories));

        _workspace.Write("game/project.nobara", """
            <NobaraProject format="1">
              <Id>example.game</Id><Name>Example</Name><Version>0.1.0</Version>
              <Modules><Package id="example.bell" version="^1.0" /></Modules>
              <Overrides>
                <Project id="example.bell" path="../kit/src/Bell/Example.Bell" />
                <Project id="nobara.event" path="../engine/src/nEvent/Nobara.Event" />
              </Overrides>
            </NobaraProject>
            """);
        _workspace.Write("game/engine.nobara", """<NobaraEngine format="1"><Loop tickRate="30"><Phase name="Simulation" fixed="true" /></Loop></NobaraEngine>""");
        _workspace.Write("game/build.nobara", """<NobaraBuild format="1"><Target name="server"><Platform>win-x64</Platform><Side>server</Side></Target></NobaraBuild>""");

        CliResult built = GameFolder.RunIn(Path.Combine(_workspace.Root, "game"), "build", "server", "--development");

        Assert.True(built.ExitCode == 0, built.ToString());
        Assert.True(_workspace.Exists("game/out/server/game/Example.Bell.dll"));
        Assert.True(_workspace.Exists("game/out/server/system/Nobara.Event.dll"));
        Assert.True(_workspace.Exists("game/out/server/lib/Example.Bell.Contracts.dll"));
    }

    private static void CopySources(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (string folder in Directory.EnumerateDirectories(source).Where(f => Path.GetFileName(f) is not ("bin" or "obj")))
        {
            CopySources(folder, Path.Combine(target, Path.GetFileName(folder)));
        }
    }
}
