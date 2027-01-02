// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.Json;

namespace Nobara.Cli.Testing;

/// <summary>How a test ended.</summary>
internal enum TestOutcome
{
    Passed,
    Failed,
    Skipped,
}

/// <summary>The result of a scenario or of a project of unit tests.</summary>
internal abstract class TestResult
{
    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    public TestOutcome Outcome { get; set; } = TestOutcome.Passed;

    /// <summary>Gets or sets why it was skipped.</summary>
    public string Reason { get; set; } = string.Empty;

    public TimeSpan Duration { get; set; }

    /// <summary>Gets the reasons of the failure, one line each.</summary>
    public List<string> Failures { get; } = [];

    public void Fail(string reason)
    {
        Outcome = TestOutcome.Failed;
        Failures.Add(reason);
    }
}

/// <summary>What a scenario did, and why it passed or failed.</summary>
internal sealed class ScenarioResult : TestResult
{
    public List<BuildResult> Builds { get; } = [];

    public List<RunResult> Runs { get; } = [];
}

/// <summary>A build of a target: one the scenario checks, or one its runs needed.</summary>
internal sealed class BuildResult
{
    public required string Target { get; init; }

    public bool Development { get; init; }

    /// <summary>Gets whether the scenario checks this build, rather than needing its result.</summary>
    public bool Checked { get; init; }

    public bool UpToDate { get; init; }

    public int ExitCode { get; init; }

    public string Log { get; init; } = string.Empty;

    public List<CheckResult> Checks { get; init; } = [];
}

/// <summary>A run of processes.</summary>
internal sealed class RunResult
{
    public bool TimedOut { get; set; }

    public List<ProcessResult> Processes { get; } = [];
}

/// <summary>A process of a run.</summary>
internal sealed class ProcessResult
{
    public required string Name { get; init; }

    public required string Target { get; init; }

    public string Skipped { get; init; } = string.Empty;

    public int? ExitCode { get; set; }

    public bool Killed { get; set; }

    public TimeSpan Duration { get; set; }

    public string Log { get; set; } = string.Empty;

    public string Data { get; set; } = string.Empty;

    public List<string> CrashReports { get; } = [];

    public List<CheckResult> Checks { get; } = [];

    public List<AssertLine> Asserts { get; } = [];

    public List<BudgetResult> Budgets { get; } = [];

    public SortedDictionary<string, double> Measures { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Writes the machine report of <c>nobara test</c>: JSON, format 1.</summary>
internal static class TestReport
{
    public static void Write(string path, string game, DateTimeOffset started, TimeSpan duration, IReadOnlyList<TestResult> results)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream file = File.Create(path);
        using var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteNumber("format", 1);
        writer.WriteString("tool", GameGenerator.EngineVersion);
        writer.WriteString("game", game);
        writer.WriteString("started", started.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        writer.WriteNumber("durationSeconds", Math.Round(duration.TotalSeconds, 3));
        writer.WriteNumber("passed", results.Count(r => r.Outcome == TestOutcome.Passed));
        writer.WriteNumber("failed", results.Count(r => r.Outcome == TestOutcome.Failed));
        writer.WriteNumber("skipped", results.Count(r => r.Outcome == TestOutcome.Skipped));
        writer.WriteStartArray("results");
        foreach (TestResult result in results)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", result is UnitTestResult ? "unit-tests" : "scenario");
            WriteCommon(writer, result);
            if (result is UnitTestResult unitTests)
            {
                WriteUnitTests(writer, unitTests);
            }
            else if (result is ScenarioResult scenario)
            {
                WriteScenario(writer, scenario);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteCommon(Utf8JsonWriter writer, TestResult result)
    {
        writer.WriteString("name", result.Name);
        writer.WriteString("description", result.Description);
        writer.WriteString("outcome", Name(result.Outcome));
        if (result.Outcome == TestOutcome.Skipped)
        {
            writer.WriteString("reason", result.Reason);
        }

        writer.WriteNumber("durationSeconds", Math.Round(result.Duration.TotalSeconds, 3));
        writer.WriteStartArray("failures");
        foreach (string failure in result.Failures)
        {
            writer.WriteStringValue(failure);
        }

        writer.WriteEndArray();
    }

    private static void WriteUnitTests(Utf8JsonWriter writer, UnitTestResult result)
    {
        writer.WriteString("module", result.Project.Module);
        writer.WriteString("scope", result.Project.Scope switch
        {
            UnitTestScope.Game => "game",
            UnitTestScope.Engine => "engine",
            _ => "deps",
        });
        writer.WriteString("project", result.Project.File);
        writer.WriteStartObject("tests");
        writer.WriteNumber("passed", result.Passed);
        writer.WriteNumber("failed", result.FailedTests.Count);
        writer.WriteNumber("skipped", result.Skipped);
        writer.WriteNumber("leftOut", result.LeftOut);
        writer.WriteEndObject();
        writer.WriteStartArray("failedTests");
        foreach (FailedTest test in result.FailedTests)
        {
            writer.WriteStartObject();
            writer.WriteString("name", test.Name);
            writer.WriteString("message", test.Message);
            if (test.File is not null)
            {
                writer.WriteString("file", test.File);
                writer.WriteNumber("line", test.Line);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteString("log", result.Log);
        writer.WriteStartArray("resultFiles");
        foreach (string file in result.ResultFiles)
        {
            writer.WriteStringValue(file);
        }

        writer.WriteEndArray();
    }

    private static void WriteScenario(Utf8JsonWriter writer, ScenarioResult result)
    {
        writer.WriteStartArray("builds");
        foreach (BuildResult build in result.Builds)
        {
            writer.WriteStartObject();
            writer.WriteString("target", build.Target);
            writer.WriteBoolean("development", build.Development);
            writer.WriteBoolean("checked", build.Checked);
            writer.WriteBoolean("upToDate", build.UpToDate);
            writer.WriteNumber("exitCode", build.ExitCode);
            writer.WriteString("log", build.Log);
            WriteChecks(writer, build.Checks);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("runs");
        foreach (RunResult run in result.Runs)
        {
            writer.WriteStartObject();
            writer.WriteBoolean("timedOut", run.TimedOut);
            writer.WriteStartArray("processes");
            foreach (ProcessResult process in run.Processes)
            {
                WriteProcess(writer, process);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteProcess(Utf8JsonWriter writer, ProcessResult process)
    {
        writer.WriteStartObject();
        writer.WriteString("name", process.Name);
        writer.WriteString("target", process.Target);
        if (process.Skipped.Length > 0)
        {
            writer.WriteString("skipped", process.Skipped);
            writer.WriteEndObject();
            return;
        }

        if (process.ExitCode is { } code)
        {
            writer.WriteNumber("exitCode", code);
        }
        else
        {
            writer.WriteNull("exitCode");
        }

        writer.WriteBoolean("killed", process.Killed);
        writer.WriteNumber("durationSeconds", Math.Round(process.Duration.TotalSeconds, 3));
        writer.WriteString("log", process.Log);
        writer.WriteString("data", process.Data);
        writer.WriteStartArray("crashReports");
        foreach (string report in process.CrashReports)
        {
            writer.WriteStringValue(report);
        }

        writer.WriteEndArray();
        WriteChecks(writer, process.Checks);
        writer.WriteStartArray("asserts");
        foreach (AssertLine assert in process.Asserts)
        {
            writer.WriteStartObject();
            writer.WriteString("name", assert.Name);
            writer.WriteBoolean("passed", assert.Passed);
            if (assert.Detail.Length > 0)
            {
                writer.WriteString("detail", assert.Detail);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("budgets");
        foreach (BudgetResult budget in process.Budgets)
        {
            writer.WriteStartObject();
            writer.WriteString("measure", budget.Budget.Measure);
            WriteNumber(writer, "min", budget.Min);
            WriteNumber(writer, "max", budget.Max);
            writer.WriteNumber("tolerance", budget.Budget.Tolerance);
            writer.WriteString("outcome", budget.Skipped ? "skipped" : budget.Passed ? "passed" : "failed");
            if (budget.Detail.Length > 0)
            {
                writer.WriteString("detail", budget.Detail);
            }

            writer.WriteStartObject("values");
            foreach ((string measure, double value) in budget.Values)
            {
                writer.WriteNumber(measure, value);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartObject("measures");
        foreach ((string name, double value) in process.Measures)
        {
            writer.WriteNumber(name, value);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteChecks(Utf8JsonWriter writer, List<CheckResult> checks)
    {
        writer.WriteStartArray("checks");
        foreach (CheckResult check in checks)
        {
            writer.WriteStartObject();
            writer.WriteString("check", check.Description);
            writer.WriteBoolean("passed", check.Passed);
            if (check.Detail.Length > 0)
            {
                writer.WriteString("detail", check.Detail);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static string Name(TestOutcome outcome) => outcome switch
    {
        TestOutcome.Passed => "passed",
        TestOutcome.Failed => "failed",
        _ => "skipped",
    };
}
