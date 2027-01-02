# The `nobara` command-line tool

This page is the reference for `nobara`, the tool that generates the solution
of a game, builds and packs its targets, launches them while the game is
developed, runs its unit tests and its scenarios, and keeps the
generated sections of the module sheets up to date. How it works inside is described in [the tool
page](../../tools/Nobara.Cli/README.md).

## Usage

```text
nobara <command> [options]
```

| Option | Applies to | Effect |
| --- | --- | --- |
| `-C`, `--directory <dir>` | Every command | Runs in this folder instead of the current one. |
| `--check` | `generate`, `docs` | Fails when a file kept in version control is out of date, without changing it. Files under `obj/` are still written. |
| `--development` | `build` | Builds for development: see [development builds](#development-builds). |
| `--game`, `--engine`, `--deps`, `--all` | `test` | Choose the modules whose unit tests run: see [what runs](#what-runs). |
| `--unit-tests` | `test` | Runs the unit tests only. |
| `--scenarios` | `test` | Runs the scenarios only. |
| `--filter <expression>` | `test` | Runs only the unit tests that match, and no scenario. The syntax is the one of `dotnet test --filter`, such as `FullyQualifiedName~Mobs`. |
| `--without <name>` | `test` | Skips what needs this capability, such as `gpu`, and the unit tests of this category. Repeat it, or separate names with commas. |
| `--no-build` | `run`, `test` | Uses the targets and the unit tests as they are, without building them. |
| `--rebuild` | `run`, `test` | Builds every target and every project of unit tests it uses, one time, even when it is up to date. |
| `--data <folder>` | `run` | Puts the data of the game in this folder instead of `out/run/<target>/`. A relative path starts from the folder of the game. |
| `--nologo` | `run` | Does not show the logo of Nobara when the command starts. |
| `-- <arguments>` | `run` | Gives every argument that follows to the game. |
| `--report <file>` | `test` | Writes the report to this file instead of `out/test/report.json`. |
| `-h`, `--help` | | Shows the usage. |
| `--version` | | Shows the version of the tool. |

| Exit code | Meaning |
| --- | --- |
| 0 | The command succeeded. |
| 1 | The command found problems, reported on the error output. |
| 2 | The command line cannot be understood. |

Problems name their file, with its line and column when they are known, as
in `engine.nobara(4,6): error NRC212: <Set> names the unknown key
'example.mobs.cuont'`. The codes are listed in [the resource compiler
page](../../tools/Nobara.ResourceCompiler/README.md#diagnostics) and [the tool
page](../../tools/Nobara.Cli/README.md#errors).

## `nobara generate`

In the folder of a game, next to [`project.nobara`](formats/project-nobara.md),
resolves the modules of the game and writes:

| File | Kept in version control | Content |
| --- | --- | --- |
| `<Name>.slnx` | Yes | The solution: the projects of the local modules and of the overrides, their auxiliary projects and contract assemblies, and the entry assembly. |
| [`project.nobara.lock`](formats/project-nobara-lock.md) | Yes | The modules of the game, transitive ones included, with their versions. |
| `obj/nobara/modules.props` | No | The [module map](../../tools/Nobara.Sdk/README.md#local-modules) that `Nobara.Sdk` reads. |
| `obj/nobara/entry/` | No | The project of the entry assembly, its `main()` for each side, and the icon of the executables. |

`<Name>` is the `<Name>` of the game, without the characters that a file name
cannot hold. The modules of the game are its `<Local>` and `<Package>`
entries and, transitively, the modules they require; optional dependencies
are not pulled in. Packages are restored with NuGet, and the version of the
lock file is kept while it satisfies every range.

The projects of the engine are in the folder `/engine/` of the solution, and
those of a [module repository](#in-a-module-repository) in a folder with the
name of the repository. A game and the module repositories it uses must build
against the same clone of the engine, and take each module from the same
folder: `generate` refuses two clones (`NCLI008`), since the same module would
be built twice. It also writes the module maps of those module repositories
and of their engine, as below.

In a folder without `project.nobara` that has a `src/` or a `tools/` folder,
such as the engine repository, `generate` writes the solution `Nobara.slnx`
from the projects `src/<folder>/<name>/<name>.csproj` and
`tools/<name>/<name>.csproj`, and the module map from those that have a
`module.nobara`.

### In a module repository

In a folder with a [`repository.nobara`](formats/repository-nobara.md) file,
`generate` finds the projects the same way and writes:

| File | Kept in version control | Content |
| --- | --- | --- |
| `<Name>.slnx` | Yes | The solution: the projects of the repository only, named after the repository. |
| `obj/nobara/modules.props` | No | The module map: the modules of the repository, of the clone of the engine, and of the module repositories it names, and the project of the core. |
| `obj/nobara/modules.props` of each clone | No | The module map of the clone, which its own projects read. It is what `generate` writes when it runs there; nothing else changes in a clone. |

From a module repository cloned next to the engine:

```sh
dotnet run --project ../nobara/tools/Nobara.Cli -- generate
dotnet build "Example Kit.slnx"
```

| Refusal | Code |
| --- | --- |
| The clone of the engine or of a module repository is missing, or the folder is something else. | `NCLI006` |
| A module depends on a module that no clone provides. | `NCLI007` |
| A module repository builds against another clone of the engine. | `NCLI008` |
| Two clones provide the same module. | `NRC200` |

[`nobara docs`](#nobara-docs) works in a module repository too; `build`,
`package`, `run`, and `test` need a game.

## `nobara build [target]`

Builds one target of [`build.nobara`](formats/build-nobara.md), or every
target. It runs `generate` first, then, for each target:

1. checks the modules of the target and [`engine.nobara`](formats/engine-nobara.md);
2. compiles and publishes the modules of the target and the entry assembly;
3. arranges the installed game in `out/<target>/`;
4. records the hash of each module and library in the distribution manifest,
   with the list of every module of the distribution, installed or not;
5. packs `out/<target>.zip`.

A client target ships the modules of both sides, since a client hosts an
integrated server; a server target ships those of the server side. The
modules that a target disables are left out.

The build stops at the first problem, before anything is compiled when the
composition is refused:

| Refusal | Code |
| --- | --- |
| A required dependency is missing, or disabled by the target. | `NRC201`, `NCLI004` |
| A module or a dependency is outside its version range. | `NRC202` |
| A platform module depends on a game module. | `NRC203` |
| The dependencies form a cycle. | `NRC204` |
| Two active modules conflict. | `NRC205` |
| Two active modules reserve the same resource. | `NRC206` |
| A short name, a configuration key, or a state is declared twice. | `NRC207` to `NRC209` |
| An initial state is not provided by an active module of its side. | `NRC210` |
| A base module has no active backend on a side where it requires one. | `NRC211` |
| `engine.nobara` names an unknown key, gives an invalid value, or names an absent module. | `NRC212`, `NRC213`, `NRC216` |
| An error policy is not allowed, or the cascade of a `disable` or `log` module would stop the game. | `NRC214`, `NRC215` |
| The target is unknown, disables an unknown or required module. | `NRC217` |
| The target is for a platform other than `win-x64`. | `NCLI001` |
| Two modules need incompatible versions of a library. | `NCLI002` |

### The installed game

```text
out/<target>/
  bin/            .NET runtime, core, entry assembly with the distribution manifest
  lib/            libraries that modules use, contract assemblies included
  system/         platform modules
  game/           game modules
  <Name>.exe      client target; <Name>Server.exe for a server target
```

A [contract assembly](../explanation/glossary.md#contract-assembly) is
installed in `lib/` when its module is installed, and also when only a module
that depends on its module is, such as a server module whose optional
dependency is a client module.

The archive `out/<target>.zip` holds the same files under a folder named
after the executable. At start-up, the core refuses to load a module or a
library whose file differs from the one the build hashed, and names the file.

### Development builds

`nobara build <target> --development` builds with the `Debug` configuration,
without ReadyToRun, and does not pack the target. Its executable accepts
`--hot-reload`: the game then runs in development mode and reloads the `.nof`
files of the modules built from projects when they change. See [the hot reload
page](../../tools/Nobara.HotReload/README.md). A release executable refuses
`--hot-reload`. [`nobara run`](#nobara-run-target) builds and launches in one
command.

### Launch options

| Option | Builds | Effect |
| --- | --- | --- |
| `--hot-reload` | Development | Runs the engine in development mode and reloads the `.nof` files that change. |
| `--profile` | All | Turns on the [profiler](../../src/Core/README.md#profiler) from start-up. |
| `--data <folder>` | All | Puts the data folders of the game (`config/`, `logs/`, `worlds/`, and the others) in this folder, instead of the user data of the system for a client or the folder of a dedicated server. |
| `--test` | All | Runs under [`nobara test`](#nobara-test-scenario): turns on the profiler, stops the game cleanly when the standard input closes, and writes the measures of the profiler to `measurements/profiler.json` of the data folder at exit. |

## `nobara package [target]`

Packs the installed game of one target, or of every target, into
`out/<target>.zip`, as the last step of `build` does. The target must have
been built.

## `nobara run <target…>`

Builds targets for development, launches them with hot reload, and waits for
them to end:

```sh
nobara run client
nobara run server client
nobara run client -- --profile
```

At least one target is required: without one, the command fails with the exit
code 2 and lists the targets of `build.nobara`. Target names ignore case.

1. Every target that is [out of date](#up-to-date-targets) is built, as
   `nobara build <target> --development` does. When a build fails, nothing is
   launched. A target that is out of date but still running is refused.
2. The processes start in the order given, without waiting for each other,
   with `--hot-reload --data <folder>`, then the arguments after `--`.
   They run in the current folder, with the environment of the command.
3. The command ends when every process has ended. One that ends does not stop
   the others: closing the window of the client leaves the server running.

A `.nof` file that changes is reloaded while the game runs. Any other change,
such as C# code, needs the command to be stopped and run again.

| | One target | Several targets |
| --- | --- | --- |
| Console | The process has it: its colors, and its input. | Each line of output follows the name of its target, as in `[server] …`; the processes receive no input. |
| `--data`, `-- <arguments>` | Accepted. | Refused, with the exit code 2. |

The data of the game, such as its worlds and its logs, is in
`out/run/<target>/`. Builds do not touch this folder, so a world outlives
them; delete it to start afresh. The settings of the player in the user data
of the system are neither read nor changed. A folder given to `--data` inside
the folder of the game, but outside `out/`, counts as a source: the target is
then built again each time the game writes there. To launch the same target
twice, such as two clients, run the command a second time with `--data` and
another folder.

Ctrl+C asks every process to stop cleanly, and the command waits for them. A
second Ctrl+C kills them, with the processes they started. The games end with
the command, even when the command itself is killed. A game interrupted while
it loads, before its first frame, ends at once with an error.

| Exit code | Meaning |
| --- | --- |
| 0 | Every process ended with the exit code 0. |
| 1 | A process ended with another exit code, which is shown with the crash report it wrote; or nothing was launched, since a file of the game cannot be read, a build failed, or a target is missing or still running. |
| 2 | The command line cannot be understood: no target, an unknown one, one given twice, or an option that several targets refuse. |

### Up-to-date targets

`run` and `test` build a target only when it is out of date: when a file of
the game, of a module built from a project, or of the core of a clone of the
engine changed since its last build, or when the command needs the other kind
of build, development or release. Both kinds share `out/<target>/`, so going
from one to the other builds the target again. `--no-build` uses the targets
as they are; `--rebuild` builds them once anyway. A release build refuses the
hot reload that `run` asks for: do not use `run --no-build` after `test` or
`build`.

## `nobara test [scenario…]`

Runs the unit tests of the modules of a game, then its scenarios, and writes
one report. The command fails when either kind fails; a failed unit test does
not keep the scenarios from running. A game that cannot be generated, or a
scenario file that is not valid, stops the command before it runs anything.

### What runs

| Command | Unit tests | Scenarios |
| --- | --- | --- |
| `nobara test`, `nobara test --game` | The modules of the game, listed with `<Local>`. | Yes |
| `nobara test --engine` | The modules built from the clone of the engine. | No |
| `nobara test --deps` | The other modules: neither of the game nor of the engine. | No |
| `nobara test --all` | All of them. | Yes |
| `nobara test <scenario…>` | None. | Those named |
| `nobara test --scenarios` | None. | Yes |
| `nobara test --unit-tests` | Those of the scope. | No |
| `nobara test --filter <expression>` | Those of the scope that match. | No |

The scope options combine: `--game --engine` tests the game and the engine. A
scenario name or `--scenarios` runs scenarios only, so neither goes with a
scope option, `--unit-tests`, or `--filter`: the exit code is then 2.

A game with neither unit tests nor scenarios in the selection is an error, and
so is a filter that no test matches.

### Unit tests

The unit tests of a module are the project `<Module>.Tests` next to its
folder: `src/Example.Mobs.Tests/Example.Mobs.Tests.csproj` for
`src/Example.Mobs/`. Any project that `dotnet test` can run with VSTest will
do. A module that comes from a package ships no tests: the command names it.

When there are unit tests to run, `test` first [generates](#nobara-generate)
the game, then builds their projects in the `Debug` configuration, runs
`dotnet test` on each in the order of their names, and reads its result
files. With `--no-build`, it does neither: the projects must have been built
before.

A project fails when a test fails, when it does not build, when its run stops
before the end, or when it has no test at all.

`--without gpu` leaves out the tests of the category `gpu`, whatever its
case: `[Trait("Category", "GPU")]` with xUnit. The line of the project gives
how many test methods were left out; a project with nothing else to run is
skipped.

The results are in `out/test/unit-tests/`, emptied by each run that has unit
tests. A scenario cannot have this name in a game with unit tests.

| Path | Content |
| --- | --- |
| `build.log` | The output of the build of every project at once. |
| `<project>/output.log` | The output of `dotnet test`. |
| `<project>/*.trx` | Its result files. |
| `<project>/left-out.txt`, `left-out.log` | The test methods that `--without` left out, and the output of their listing. |
| `<project>/build.log`, `errors.log` | The output and the errors of the build of this project, when the build of all of them failed. |

### Scenarios

The scenarios of the game run with the [Nobara Scenarios
Framework](../explanation/glossary.md#nobara-scenarios-framework): each folder of `scenarios/` that holds a
[`scenario.nobara`](formats/scenario-nobara.md) file, in the order of their
names, or those named. A name can hold `*`, which stands for any text:
`nobara test 0*` runs `01-boot` and `02-loop`. The guide [Write an automated
scenario](../guides/write-an-automated-scenario.md) walks through one.

For each scenario, `test`:

1. skips it when it needs a capability given to `--without`;
2. runs its steps in order: a `<Build>` builds a target and checks the result
   and the output of the build; a `<Run>` builds the targets of its processes
   when they are [out of date](#up-to-date-targets), chooses its free ports, starts its processes,
   waits for them to end, and checks them;
3. kills every process still running when the runs take longer than the
   timeout of the scenario, and fails it.

Each process starts with `--data <folder> --test` and the arguments of the
scenario, its settings written to `config/settings.xml` of its data folder.
A scenario fails when a process:

- ends with another exit code than expected, 0 by default; a crash report of
  its data folder is named;
- lacks an expected line, in order, or holds a forbidden one: `ASSERT FAIL`
  and `SCENARIO FAIL` always are;
- exceeds a budget, or does not report its measure;
- does not stop within 30 seconds once asked, or does not start because the
  process it waits for was not ready.

It also fails, before it starts any process, when no port is free for a
`<Port>`.

The output goes to `out/test/`, emptied for each scenario that runs:

| Path | Content |
| --- | --- |
| `report.json` | The machine report of the last run: see [the report](#the-report). |
| `<scenario>/<process>.log` | The output of a process, both streams merged by time stamp. |
| `<scenario>/<process>/` | Its data folder: `config/`, `logs/` with its crash reports, `measurements/`. A process of the same name in a later run of the scenario keeps it. |
| `<scenario>/build-<target>.log` | The output of a build. |

The console shows a line per project of unit tests and per scenario, `PASS`,
`FAIL` with each reason, or `SKIP` with its reason, then a summary that counts
both. The exit code is 0 when nothing failed, skipped ones included, and 1
otherwise.

### Measures

A measure is a named number that a process reports, read once it ended:

- a line `MEASURE <name> <value>` of its output, the value in invariant
  notation; text after the value is ignored, and the last line of a name
  wins;
- a number of a JSON file of `measurements/` in its data folder: its name is
  the name of the file, then the path to the number, such as
  `bots.totals.bytesReceived` or `bots.each[3].roundTripMs`.

`--test` writes the profiler to `measurements/profiler.json`, by context,
kind, module, and name. A phase has no module: the mean duration of the
phase `Simulation` of the server is `profiler.server.phase.Simulation.meanMs`.
Each entry gives `calls`, `totalMs`, `meanMs`, `maxMs`, `allocatedBytes`, and
`gcMs`, since start-up or since a module called `Profiler.Reset()`.

### The report

`report.json` is a JSON object, `format` 1:

| Field | Content |
| --- | --- |
| `format` | `1`. |
| `tool`, `game` | The version of the tool and the name of the game. |
| `started`, `durationSeconds` | When the run started, in UTC, and how long it took. |
| `passed`, `failed`, `skipped` | The number of results of each outcome: a project of unit tests counts as one. |
| `results` | One object per result, in the order they ran: the unit tests, then the scenarios. |

A result has a `kind`, `unit-tests` or `scenario`, a `name`, a
`description`, an `outcome` (`passed`, `failed`, or `skipped` with its
`reason`), a `durationSeconds`, and its `failures`, one sentence each. A
reader ignores the kinds it does not know: others may be added to the format.

The result of a project of unit tests adds:

| Field | Content |
| --- | --- |
| `module`, `scope` | The identifier of the module, and `game`, `engine`, or `deps`. |
| `project` | The project file. |
| `tests` | The number of tests `passed`, `failed`, and `skipped`, and of test methods `leftOut` by `--without`. |
| `failedTests` | Each failed test: `name`, `message`, and, when known, `file` and `line`. |
| `log`, `resultFiles` | The output of `dotnet test`, empty when it did not run, and its result files. |

A scenario adds:

| Field | Content |
| --- | --- |
| `builds` | Each build: `target`, `development`, `checked` (a `<Build>` of the scenario) or not (needed by a run), `upToDate`, `exitCode`, `log`, `checks`. |
| `runs` | Each run: `timedOut`, and its `processes`. |
| `processes` | `name`, `target`, `skipped` with its reason, or `exitCode` (`null` when killed), `killed`, `durationSeconds`, `log`, `data`, `crashReports`, `checks`, `asserts`, `budgets`, and every `measures`. |

A check has `check`, `passed`, and `detail` when it failed. An assertion has
`name`, `passed`, and `detail`. A budget has `measure`, `min`, `max` (with
the tolerance applied, `null` when absent), `tolerance`, `outcome`, `detail`,
and the `values` it checked.

## `nobara docs`

Rewrites, in each `src/<folder>/README.md`, the sections between
`nobara:generated` markers, from the `module.nobara` of the module of the
folder:

```markdown
<!-- nobara:generated:begin dependencies -->
<!-- nobara:generated:end -->
```

| Section | Content |
| --- | --- |
| `level` | Level and side, the sides where the module requires a backend, and the module it is a backend of. |
| `dependencies` | Required and optional dependencies with their ranges, and third-party libraries. |
| `states` | States provided, with their side. |
| `configuration` | Configuration keys: scope, type, default, bounds or values, side. |

The module of a folder is the one whose identifier starts the identifiers of
the others, such as `example.voxel` for `example.voxel.renderer`. A marker
can name another module of the folder after its section:
`<!-- nobara:generated:begin level example.voxel.renderer -->`. The sheet of
the core, which is not a module, gets fixed text.

With `--check`, `docs` fails when a section is out of date; the CI runs it.

## Known limitations

- Only `win-x64` is built, and only the main executable of each side.
- `nobara new` does not exist yet.
- `nobara run` launches development builds only, and does not build or start
  again when code changes.
- `nobara run` refuses a game with a target named `run`, unless `--data` is
  given: the builds of that target would delete the data of the others.
- `nobara test` runs the projects of unit tests one after the other, without a
  time limit, and only with VSTest: a `global.json` that selects
  Microsoft.Testing.Platform is not supported.
- `nobara test --without` reads the trait `Category` only, not `TestCategory`
  of other test frameworks. It does not count what it leaves out of a project
  with several target frameworks: such a project fails when no test remains.
- `nobara test --engine` tests the modules that the game uses, not the core
  nor the other modules of the engine.
- `nobara test` runs one scenario at a time, on the machine where it runs.
  A process stops cleanly only through its standard input: it must be an
  executable that the tool generated.
- A target is out of date only by its files: a change of the SDK, or of a
  package of the same version, needs `--rebuild`.
