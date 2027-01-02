// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Nobara.Cli.Testing;

/// <summary>A unit test that failed.</summary>
/// <param name="Name">The display name of the test.</param>
/// <param name="Message">The message of the failure.</param>
/// <param name="File">The source file the failure comes from, or <see langword="null"/> when it is not known.</param>
/// <param name="Line">The line in <paramref name="File"/>, or 0.</param>
internal sealed record FailedTest(string Name, string Message, string? File, int Line)
{
    /// <summary>The failure on one line: the test, its message, and where it is.</summary>
    public override string ToString() =>
        $"{Name}: {string.Join(" ", Message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))}{(File is null ? string.Empty : $" ({File}:{Line})")}";
}

/// <summary>Reads the result files of <c>dotnet test</c>, in the TRX format.</summary>
internal sealed partial class TrxResults
{
    public int Passed { get; private set; }

    public int Skipped { get; private set; }

    public List<FailedTest> Failed { get; } = [];

    public int Total => Passed + Skipped + Failed.Count;

    /// <summary>Gets why the run stopped, when the test host reported an error that belongs to no test.</summary>
    public string? RunError { get; private set; }

    /// <summary>Reads files, one per target framework of the project, as one result.</summary>
    /// <exception cref="XmlException">A file is not complete.</exception>
    public static TrxResults Read(IEnumerable<string> files)
    {
        var results = new TrxResults();
        foreach (string file in files)
        {
            results.Add(XDocument.Load(file));
        }

        return results;
    }

    private void Add(XDocument document)
    {
        foreach (XElement result in document.Descendants().Where(e => e.Name.LocalName == "UnitTestResult"))
        {
            switch ((string?)result.Attribute("outcome"))
            {
                case "Passed":
                    Passed++;
                    break;
                case "Failed" or "Error" or "Timeout" or "Aborted":
                    Failed.Add(ReadFailure(result));
                    break;
                default:
                    Skipped++;
                    break;
            }
        }

        // A crash of the test host is the last error of the run; xUnit also writes one per failed test, "<test> [FAIL]".
        RunError = document.Descendants()
            .Where(e => e.Name.LocalName == "RunInfo" && (string?)e.Attribute("outcome") == "Error")
            .Select(e => e.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault())
            .LastOrDefault(l => l is not null && !l.EndsWith("[FAIL]", StringComparison.Ordinal)) ?? RunError;
    }

    private static FailedTest ReadFailure(XElement result)
    {
        string Text(string name) => result.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? string.Empty;

        // The first frame whose source is on this machine: those of the test framework name files of its own build.
        foreach (Match frame in Frame().Matches(Text("StackTrace")))
        {
            string file = frame.Groups["file"].Value;
            if (File.Exists(file))
            {
                return new FailedTest(Name(result), Text("Message"), file, int.Parse(frame.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return new FailedTest(Name(result), Text("Message"), null, 0);
    }

    private static string Name(XElement result) => (string?)result.Attribute("testName") ?? string.Empty;

    [GeneratedRegex(@" in (?<file>[^\r\n]+):line (?<line>\d+)")]
    private static partial Regex Frame();
}
