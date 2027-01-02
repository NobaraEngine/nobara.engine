# Nobara.Cli

`Nobara.Cli` is the command-line tool `nobara`. It turns the folder of a game
into a generated solution, then into an installed game and a zip archive for
each build target, refuses any composition of modules that cannot run,
launches the game during its development, and runs its unit tests and its
automated scenarios. In the engine repository, it generates the solution and keeps the generated
sections of the module sheets up to date. Every command is described in [the
command-line reference](https://github.com/NobaraEngine/docs/blob/main/reference/cli.md).

## Running it

From a clone of this repository:

```sh
dotnet run --project tools/Nobara.Cli -- generate
```

As a local tool of a repository, from a package in a local feed:

```sh
dotnet pack tools/Nobara.Cli -c Release -o artifacts/packages
dotnet tool restore
dotnet nobara --help
```

The tool manifest `.config/dotnet-tools.json` of this repository names the
package `Nobara.Cli`. A game that builds against a clone of the engine adds
the same entry to its own manifest, and the feed of the clone to its
`NuGet.config`.

## What it does

| Command | Steps |
| --- | --- |
| `generate` | Resolves the modules of the game, then writes the solution, `obj/nobara/modules.props`, `project.nobara.lock`, and the entry assembly in `obj/nobara/entry/`. In the engine repository, writes `Nobara.slnx` and `obj/nobara/modules.props`; in a module repository, `<Name>.slnx` and the module maps. |
| `build` | Runs `generate`, then, for each target: checks the target, publishes its modules and the entry assembly, arranges the installed game in `out/<target>/`, records the hashes in the distribution manifest, and packs `out/<target>.zip`. |
| `package` | Packs a built target again. |
| `docs` | Rewrites the generated sections of `src/*/README.md`. |
| `run` | Builds the named targets for development when out of date, starts them with `--hot-reload` and a data folder in `out/run/`, and waits for them to end. |
| `test` | Finds the unit tests of the selected modules and reads the scenarios. Builds the projects of unit tests and runs each with `dotnet test`; then, for each scenario: builds the targets it uses when out of date, starts its processes, stops them, and checks their output and their measures; writes `out/test/report.json`. |

### Resolution of the modules

The modules of a game are its local modules, the packages it lists, and the
modules they require, transitively. A required dependency that no entry of
`project.nobara` provides is a module of the game too: an override provides
it when `<Overrides>` names it, a NuGet package otherwise. Optional
dependencies are never pulled in, and backends never are either, since no
module depends on a backend.

Packages are restored with NuGet through a project generated in
`obj/nobara/restore/`, so the `NuGet.config` and the package cache of the
game apply. The version recorded in `project.nobara.lock` is kept while it
satisfies every range that requires the package; otherwise NuGet chooses the
lowest version that does. The manifest of a package module is read from its
assembly.

When an override points into a clone of the engine, the folder above it that
holds `src/Core/Nobara.Core/Nobara.Core.csproj`, the game builds against the
sources of that clone: the module map sets `NobaraCoreProject`, and the entry
assembly references the projects of the core and of the hot reload library.
Otherwise both are the packages `Nobara.Core` and `Nobara.HotReload`, in the
version of the tool.

### Module repositories

A [module repository](https://github.com/NobaraEngine/docs/blob/main/reference/formats/repository-nobara.md) names
clones in its `repository.nobara`: `RepositoryGraph` reads the modules of the
engine, of the repository, and of every module repository reached through the
named ones, and checks that they agree on the engine and that each module has
one source and every dependency.

A project reads the module map of the clone that holds it, not the one of the
solution that builds it. Two consequences:

- `generate` writes the map of every clone of the graph, since a fresh clone
  has none. The content is the one that the clone would generate itself, so
  the maps do not depend on which repository ran the command last;
- a game that uses a module repository, through an override into it, loads its
  graph too, and is refused when the graph takes the engine or a module from
  another folder than the game does. When only module repositories bring the
  engine, the game builds against theirs.

### The entry assembly

`nobara generate` writes the project of the entry assembly,
`obj/nobara/entry/<Name>.csproj`, whose name is the name of the game without
spaces, and its `Program.g.cs`, which holds the `main()` of the client and of
the server. Each calls `Engine.Run`. A build of a target writes
`obj/nobara/entry/target.props`, imported by the project, with the platform,
the `main()` of the side of the target, the modules of the target, and the
distribution manifest to embed as `nobara/distribution.pb`. The manifest
lists the modules that the target installs, with their hashes, and,
separately, every module of the distribution, including those of the other
side and those that the target disables.

### The installed game

A build publishes the entry assembly with the modules of the target:
self-contained, ReadyToRun outside development builds. It then arranges the
output from the dependency file of the entry assembly:

| Folder | Content |
| --- | --- |
| `bin/` | The .NET runtime, the core and its libraries, the entry assembly, and its dependency file, which names only what `bin/` holds. |
| `system/`, `game/` | The assembly of each module of the target, by level. |
| `lib/` | The libraries that only modules use. |
| Root | `<Name>.exe` for a client target, `<Name>Server.exe` for a server target. |

The executable is the launcher that `dotnet publish` produced, changed to
start `bin/<entry>.dll`. Modules of the distribution that the target leaves
out, and build-time assemblies (`.Build`, `.Generators`, `.Analyzers`,
`.TypeGen`, `.Tests`, `.Benchmarks`), are not installed.

The SHA-256 of each module assembly and of each file of `lib/` goes into the
distribution manifest, which the entry assembly is then built again to
embed. The core checks them before it loads anything.

### The modules of a target

A client target ships the modules of both sides, because a client hosts an
integrated server, and is checked on both sides. A server target ships the
modules of the server side. The modules that the target disables are left
out of both.

### Up-to-date targets

A successful build writes `obj/nobara/targets/<target>/inputs.stamp`: a hash
of the path, size, and time of every input file, the kind of build, and the
version and time of the tool. The input files are those of the game, but
`bin/`, `obj/`, `out/`, and `scenarios/`; those of each module built from a
project outside the game, the whole folder of its module in a clone of the
engine or of a module repository; and the core and the hot reload library of that clone. `nobara run`
and `nobara test` build a target again when its stamp differs.

### Development runs

`nobara run` starts the executables attached to its own console, so Windows
sends Ctrl+C to the tool and to every game at once. Each game stops cleanly by
itself, and the tool only ignores the first Ctrl+C. The second one ends the
processes.

The processes are in a Windows job that ends with its last handle, which only
the tool holds: whatever ends the tool ends the games and their children. A
single process inherits the console. With several, the tool reads their
outputs, each stream on a thread of its own, and writes them line by line.

Before a build, the tool opens the executable of the target for writing, which
Windows refuses while it runs: the build would otherwise delete a part of the
installed game before it fails.

### Unit test runs

`nobara test` finds the project `<Module>.Tests` next to each module of the
scope. A module is of the game when `<Local>` lists it, of the engine when the
nearest clone above it is one of the engine, and a dependency otherwise. The
modules are resolved only when there are unit tests to find: a game whose own
modules have none goes straight to its scenarios.

Every project is first built at once, through the solution
`obj/nobara/unit-tests.slnx`, which shares the build of their common
references. When that fails, each project is built alone, so that only those
that do not compile fail. Their first errors come from a log that MSBuild
writes for errors only.

Each project then runs with `dotnet test --no-build` and the TRX logger. The
tool reads the counts, the messages, and the places of the failures in the
result files, never in the console output, which depends on the language of
the SDK. The place of a failure is the first frame of its stack trace whose
source file exists on the machine.

`--without` becomes the filter `Category!=<name>`. Since a test that the filter
leaves out is absent from the result files, the tool also asks `dotnet vstest`
to list the tests of these categories in a file: this tells a project whose
every test needs a capability from an empty one.

### Scenario runs

`nobara test` runs the scenarios of the [Nobara Scenarios
Framework](https://github.com/NobaraEngine/docs/blob/main/explanation/glossary.md#nobara-scenarios-framework). It
reads every selected `scenario.nobara` before it runs one, and
runs the scenarios one after the other. For a run, it chooses its ports by
binding a UDP and a TCP socket of the loopback to the same port, all held
until each port is chosen. It tries up to 4,096 ports for each, since
Windows may reserve hundreds of them in a row for TCP alone; when none is
free, the scenario fails. Each process gets its data folder,
`out/test/<scenario>/<process>/`, with `--data`; its `measurements/` folder
is emptied before it starts. With `--test`, the generated `main()` watches
the standard input on a thread of its own and asks the main context to stop
when it closes; it writes the profiler at exit, once `Engine.Run` returns.

The tool polls the processes every 20 ms: it starts those whose process is
ready, asks to stop those whose companion ended, and kills every process,
with its children, past the timeout of the scenario. The outputs are merged
by the time stamp of each entry once the process has ended. A process
killed by the tool has no exit code.

## Errors

Errors name the file, with its line and column when they are known, or the
module. The codes `NRC…` come from [the resource
compiler](../Nobara.ResourceCompiler/README.md#diagnostics); the tool adds:

| Code | Meaning |
| --- | --- |
| `NCLI001` | A target is for a platform that this version does not build. |
| `NCLI002` | Two modules need versions of a library that no single version satisfies. |
| `NCLI003` | A module folder has no project file named after the module. |
| `NCLI004` | The module packages cannot be restored. |
| `NCLI005` | A scenario file cannot be read or is not valid. |
| `NCLI006` | A folder that `repository.nobara` names does not exist, or is not a clone of the engine or a module repository. |
| `NCLI007` | A module of a module repository depends on a module that none of its clones provides. |
| `NCLI008` | A game or a module repository would build the engine or a module from two clones. |
| `NCLI009` | A module that a game takes from a module repository requires a module that the game does not override. |

The exit code is 0 on success, 1 when problems were found or a unit test or
a scenario failed, and 2 when the command line cannot be understood.

## Building and testing

```sh
dotnet build tools/Nobara.Cli
dotnet test tools/Nobara.Cli.Tests
```

The tests of generation, refusals, module sheets, and scenarios run in
scratch folders. The tests of `run` and `test` install a stand-in executable,
`tools/Nobara.Cli.Tests/FakeGame/`, as the executables of a game, and give
it what to do through its environment: log, write measures, wait, crash.
The tests of unit test runs build small projects in scratch games.
Those of `run` start the tool in a console of its own, without a window, and
send Ctrl+C to it.
The tests of a whole build pack the core, the resource compiler, and the hot
reload library into a scratch feed, build the sample game of
`tools/Nobara.Cli.Tests/SampleGame/` for its two targets, and run the server
executable and a scenario of the game. Another builds and tests a module
repository against a copy of the core and of nEvent, then a game that uses it. They need the SDK in `artifacts/packages` and, once, the .NET
runtime packs from nuget.org.

## Known limitations

- A module that a game takes from a module repository does not bring its
  dependencies: the game overrides each of them. The error `NCLI009` gives the
  missing entries.
- A `<Local>` entry that points into a module repository is not checked
  against the clones of that repository: use an override.
- Only the platform `win-x64` is built, and only the main executable: no
  variants, no Native AOT.
- The icon of the game becomes the icon of the executables; it must be a PNG
  image of at most 256x256 pixels.
- Module packages are found only when their assembly is named after the
  module; their plugins are not found.
- A module project compiles against the lowest version of a package that its
  range admits, while the installed game holds the version of the lock file.
- A development build watches the resources of the modules built from sources
  in their default `Resources/` folder, with the plugins of their
  dependencies as built in the `Debug` configuration.
- `package` packs the last build of a target; it does not build it.
- `test` runs one scenario at a time, on this machine. It stops a process
  cleanly only by closing its standard input, which the generated `main()`
  watches under `--test`; another executable is killed past the timeout.
- `run` and `test` find a target out of date by its files only: a change of the SDK,
  or of a package of the same version, needs `--rebuild`.
- `test` runs the projects of unit tests one after the other, without a time
  limit, and with VSTest only, not with Microsoft.Testing.Platform.
- `test --without` reads the trait `Category` only, and does not count what it
  leaves out of a project of unit tests with several target frameworks.
- `test --engine` tests the modules of the engine that the game uses, not the
  core, which is not a module.
