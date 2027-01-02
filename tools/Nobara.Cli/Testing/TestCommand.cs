// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Diagnostics;
using System.Text.RegularExpressions;
using Nobara.ResourceCompiler;

namespace Nobara.Cli.Testing;

/// <summary>
/// <c>nobara test [scenario…]</c>: runs the unit tests of the modules and the
/// scenarios of <c>scenarios/</c>, or the scenarios named, writes one report,
/// and tells whether everything passed.
/// </summary>
internal static class TestCommand
{
    /// <summary>The folder of the scenarios of a game.</summary>
    public const string ScenariosFolder = "scenarios";

    /// <summary>Runs the command.</summary>
    /// <param name="directory">The folder of the game.</param>
    /// <param name="patterns">The scenarios to run, by name, <c>*</c> standing for any text; every scenario that the options select when empty.</param>
    /// <param name="options">What to run, and how.</param>
    /// <param name="reportPath">Where to write the machine report; <c>out/test/report.json</c> when <see langword="null"/>.</param>
    /// <param name="reporter">Receives the progress and the problems.</param>
    /// <returns><see langword="true"/> when nothing failed.</returns>
    public static bool Run(string directory, IReadOnlyList<string> patterns, TestOptions options, string? reportPath, Reporter reporter)
    {
        var diagnostics = new DiagnosticBag();
        GameFiles? files = GameFiles.Read(directory, engine: true, build: true, diagnostics);
        if (!reporter.Report(diagnostics.Items) || files is null)
        {
            return false;
        }

        string scenariosFolder = Path.Combine(files.Root, ScenariosFolder);
        List<string> folders = options.Scenarios && Directory.Exists(scenariosFolder)
            ? Directory.EnumerateDirectories(scenariosFolder).Where(f => File.Exists(Path.Combine(f, Scenario.FileName))).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        if (!FindUnitTests(files, options, reporter, out IReadOnlyList<UnitTestProject> projects))
        {
            return false;
        }

        if (folders.Count == 0 && projects.Count == 0)
        {
            string noScenario = $"no scenario in {scenariosFolder}: a scenario is a folder with a {Scenario.FileName} file.";
            const string NoUnitTests = "no unit tests: no selected module has a project <Module>.Tests next to its folder.";
            reporter.Error(options.UnitTests == UnitTestScope.None ? noScenario : options.Scenarios ? $"{noScenario} {char.ToUpperInvariant(NoUnitTests[0])}{NoUnitTests[1..]}" : NoUnitTests);
            return false;
        }

        if (projects.Count > 0 && folders.Any(f => string.Equals(Path.GetFileName(f), UnitTestRunner.FolderName, StringComparison.OrdinalIgnoreCase)))
        {
            reporter.Error($"the scenario '{UnitTestRunner.FolderName}' would write its results over those of the unit tests: give it another name.");
            return false;
        }

        var selected = new List<string>();
        foreach (string pattern in patterns)
        {
            var regex = new Regex("^" + Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            List<string> matches = folders.Where(f => regex.IsMatch(Path.GetFileName(f))).ToList();
            if (matches.Count == 0)
            {
                reporter.Error($"no scenario matches '{pattern}'; scenarios: {string.Join(", ", folders.Select(Path.GetFileName))}");
                return false;
            }

            selected.AddRange(matches.Where(m => !selected.Contains(m)));
        }

        if (patterns.Count == 0)
        {
            selected = folders;
        }

        var scenarios = new List<Scenario>();
        foreach (string folder in selected)
        {
            var scenarioDiagnostics = new DiagnosticBag();
            Scenario? scenario = ScenarioReader.Read(folder, scenarioDiagnostics);
            reporter.Report(scenarioDiagnostics.Items);
            if (scenario is not null)
            {
                scenarios.Add(scenario);
            }
        }

        if (scenarios.Count != selected.Count)
        {
            return false;
        }

        string results = Path.Combine(files.Root, "out", "test");
        string report = reportPath is null ? Path.Combine(results, "report.json") : Path.GetFullPath(reportPath, directory);
        DateTimeOffset started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var outcomes = new List<TestResult>();
        outcomes.AddRange(RunUnitTests(files, projects, options, results, reporter));

        var runner = new ScenarioRunner(files, options, reporter, results);
        foreach (Scenario scenario in scenarios)
        {
            reporter.Info($"== {scenario.Name}");
            ScenarioResult result = runner.Run(scenario);
            outcomes.Add(result);
            Print(result, reporter);
        }

        TestReport.Write(report, files.Project.Name, started, watch.Elapsed, outcomes);
        int passed = outcomes.Count(r => r.Outcome == TestOutcome.Passed);
        int failed = outcomes.Count(r => r.Outcome == TestOutcome.Failed);
        int skipped = outcomes.Count(r => r.Outcome == TestOutcome.Skipped);
        if (projects.Count > 0)
        {
            reporter.Info($"{projects.Count} projects of unit tests, {scenarios.Count} scenarios:");
        }

        reporter.Info($"{passed} passed, {failed} failed, {skipped} skipped in {watch.Elapsed.TotalSeconds:0.0} s. Report: {report}");
        ReportFailed("unit tests", outcomes.OfType<UnitTestResult>(), reporter);
        ReportFailed("scenarios", outcomes.OfType<ScenarioResult>(), reporter);

        // A filter that matches nothing anywhere is more likely a mistake than a success.
        if (outcomes.Count > 0 && outcomes.All(r => r is UnitTestResult { FilteredOut: true }))
        {
            reporter.Error($"no unit test matches the filter '{options.Filter}'.");
            return false;
        }

        return failed == 0;
    }

    // Generates the game, as its unit tests need the module map, unless there is nothing to test.
    private static bool FindUnitTests(GameFiles files, TestOptions options, Reporter reporter, out IReadOnlyList<UnitTestProject> projects)
    {
        projects = [];
        if (options.UnitTests == UnitTestScope.None || (options.UnitTests == UnitTestScope.Game && !UnitTestDiscovery.GameHasTests(files)))
        {
            return true;
        }

        Resolution? resolution = options.NoBuild ? GameGenerator.Resolve(files, reporter) : GameGenerator.Generate(files, check: false, reporter);
        if (resolution is null)
        {
            return false;
        }

        UnitTestSet found = UnitTestDiscovery.Find(resolution, options.UnitTests);
        if (found.Packages.Count > 0)
        {
            reporter.Info($"Modules from packages, which ship no unit tests: {string.Join(", ", found.Packages)}.");
        }

        projects = found.Projects;
        return true;
    }

    private static List<UnitTestResult> RunUnitTests(GameFiles files, IReadOnlyList<UnitTestProject> projects, TestOptions options, string results, Reporter reporter)
    {
        var outcomes = new List<UnitTestResult>();
        if (projects.Count == 0)
        {
            return outcomes;
        }

        var runner = new UnitTestRunner(files, options, results);
        if (!options.NoBuild)
        {
            reporter.Info($"Building {projects.Count} projects of unit tests.");
        }

        runner.Prepare(projects);
        foreach (UnitTestProject project in projects)
        {
            reporter.Info($"== {project.Name}");
            UnitTestResult result = runner.Run(project);
            outcomes.Add(result);
            Print(result, reporter);
        }

        return outcomes;
    }

    private static void ReportFailed(string kind, IEnumerable<TestResult> results, Reporter reporter)
    {
        string names = string.Join(", ", results.Where(r => r.Outcome == TestOutcome.Failed).Select(r => r.Name));
        if (names.Length > 0)
        {
            reporter.Error($"{kind} failed: {names}");
        }
    }

    private static void Print(UnitTestResult result, Reporter reporter)
    {
        string leftOut = result.LeftOut > 0 && result.Outcome != TestOutcome.Skipped ? $", {result.LeftOut} left out by --without" : string.Empty;
        string counts = $"{result.Passed} passed, {result.FailedTests.Count} failed, {result.Skipped} skipped{leftOut}";
        switch (result.Outcome)
        {
            case TestOutcome.Skipped:
                reporter.Info($"SKIP {result.Name}: {result.Reason}");
                break;
            case TestOutcome.Passed:
                reporter.Info($"PASS {result.Name}: {counts} ({result.Duration.TotalSeconds:0.0} s)");
                break;
            default:
                foreach (string failure in result.Failures)
                {
                    reporter.Info("  " + failure);
                }

                reporter.Info($"FAIL {result.Name}: {counts} ({result.Duration.TotalSeconds:0.0} s); logs in {Path.Combine("out", "test", UnitTestRunner.FolderName, result.Name)}");
                break;
        }
    }

    private static void Print(ScenarioResult result, Reporter reporter)
    {
        switch (result.Outcome)
        {
            case TestOutcome.Skipped:
                reporter.Info($"SKIP {result.Name}: {result.Reason}");
                break;
            case TestOutcome.Passed:
                foreach (ProcessResult process in result.Runs.SelectMany(r => r.Processes))
                {
                    if (process.Skipped.Length > 0)
                    {
                        reporter.Info($"  {process.Name} skipped: {process.Skipped}");
                    }

                    foreach (BudgetResult budget in process.Budgets)
                    {
                        string values = string.Join(", ", budget.Values.Take(3).Select(v => FormattableString.Invariant($"{v.Measure} = {v.Value:0.###}")));
                        reporter.Info($"  {process.Name}: budget {budget.Budget.Measure} {(budget.Skipped ? budget.Detail : "held")}{(values.Length > 0 ? ": " + values : string.Empty)}{(budget.Values.Count > 3 ? ", …" : string.Empty)}");
                    }
                }

                reporter.Info($"PASS {result.Name} ({result.Duration.TotalSeconds:0.0} s)");
                break;
            default:
                foreach (string failure in result.Failures)
                {
                    reporter.Info("  " + failure);
                }

                reporter.Info($"FAIL {result.Name} ({result.Duration.TotalSeconds:0.0} s); logs in {Path.Combine("out", "test", result.Name)}");
                break;
        }
    }
}
