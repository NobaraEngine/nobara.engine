// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// A stand-in for a game started by nobara run or nobara test. It reads
// --data <folder> and --test, then, in order, as its environment variables
// say. A name followed by _CLIENT or _SERVER is for the executable of that
// side only, and wins:
//   FAKE_DIRECTORY   logs the folder it runs in
//   FAKE_CHILD       starts a child that never ends, and logs 'child <process id>'
//   FAKE_LINES       lines to log, separated by '|'; a line starting with ! goes to the error output
//   FAKE_FLOOD       logs that many lines of a thousand characters, more than a pipe holds, then 'flood written'
//   FAKE_SETTINGS    logs the settings file of its data folder
//   FAKE_MEASURES    writes measurements/<name>.json: name=json;name=json
//   FAKE_CRASH_REPORT writes logs/crash-<n>.txt
//   FAKE_WAIT        'input' waits for the standard input to close; a number waits that many milliseconds;
//                    'cancel' waits for Ctrl+C; 'stubborn' ignores it and never ends
//   FAKE_CRASH       throws an exception that nothing catches
//   FAKE_EXIT        the exit code, 0 by default
// With --interrupt <process id>, it only sends Ctrl+C to the console of a process.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

if (args is ["--interrupt", var console])
{
    return Interrupter.Interrupt(uint.Parse(console, CultureInfo.InvariantCulture)) ? 0 : 1;
}

using var interrupted = new ManualResetEventSlim();
if (Variable("FAKE_WAIT") is "cancel" or "stubborn")
{
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        interrupted.Set();
    };
}

string? data = null;
int index = Array.IndexOf(args, "--data");
if (index >= 0)
{
    data = args[index + 1];
}

Log($"started with {string.Join(' ', args.Where(a => a != data))}");
foreach (string variable in new[] { "NOBARA_BOT_COUNT", "NOBARA_BOT_SCRIPT", "NOBARA_BOT_ADDRESS", "FAKE_ROLE" })
{
    if (Environment.GetEnvironmentVariable(variable) is { } value)
    {
        Log($"{variable}={value}");
    }
}

if (Variable("FAKE_DIRECTORY") is not null)
{
    Log("directory " + Environment.CurrentDirectory);
}

if (Variable("FAKE_CHILD") is not null)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
    foreach (string name in start.Environment.Keys.Where(k => k.StartsWith("FAKE_", StringComparison.Ordinal)).ToList())
    {
        start.Environment.Remove(name);
    }

    start.Environment["FAKE_WAIT"] = "stubborn";
    Log($"child {Process.Start(start)!.Id}");
}

foreach (string line in (Variable("FAKE_LINES") ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries))
{
    if (line.StartsWith('!'))
    {
        Log(line[1..], error: true);
    }
    else
    {
        Log(line);
    }
}

if (Variable("FAKE_FLOOD") is { } flood)
{
    string filler = new('x', 1000);
    for (int i = int.Parse(flood, CultureInfo.InvariantCulture); i > 0; i--)
    {
        Log(filler);
    }

    Log("flood written");
}

if (Variable("FAKE_SETTINGS") is not null && data is not null)
{
    string settings = Path.Combine(data, "config", "settings.xml");
    Log("settings: " + (File.Exists(settings) ? File.ReadAllText(settings).ReplaceLineEndings(" ") : "none"));
}

if (Variable("FAKE_MEASURES") is { } measures && data is not null)
{
    Directory.CreateDirectory(Path.Combine(data, "measurements"));
    foreach (string measure in measures.Split(';', StringSplitOptions.RemoveEmptyEntries))
    {
        int equals = measure.IndexOf('=');
        File.WriteAllText(Path.Combine(data, "measurements", measure[..equals] + ".json"), measure[(equals + 1)..]);
    }
}

if (Variable("FAKE_CRASH_REPORT") is not null && data is not null)
{
    Directory.CreateDirectory(Path.Combine(data, "logs"));
    File.WriteAllText(Path.Combine(data, "logs", $"crash-{DateTime.UtcNow.Ticks}-server.txt"), "a crash");
}

switch (Variable("FAKE_WAIT"))
{
    case "input":
        while (Console.In.ReadLine() is not null)
        {
        }

        Log("standard input closed: stopping");
        break;
    case "cancel":
        Log("waiting");
        interrupted.Wait();
        Log("Ctrl+C: stopping");
        break;
    case "stubborn":
        Log("waiting");
        interrupted.Wait();
        Log("Ctrl+C: ignored");
        Thread.Sleep(Timeout.Infinite);
        break;
    case { } milliseconds:
        Thread.Sleep(int.Parse(milliseconds, CultureInfo.InvariantCulture));
        break;
}

if (Variable("FAKE_CRASH") is not null)
{
    throw new InvalidOperationException("the fake game crashes");
}

return int.Parse(Variable("FAKE_EXIT") ?? "0", CultureInfo.InvariantCulture);

static string? Variable(string name) =>
    Environment.GetEnvironmentVariable(name + (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).EndsWith("Server", StringComparison.Ordinal) ? "_SERVER" : "_CLIENT"))
    ?? Environment.GetEnvironmentVariable(name);

static void Log(string message, bool error = false)
{
    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ", CultureInfo.InvariantCulture) + message;
    (error ? Console.Error : Console.Out).WriteLine(line);
}

/// <summary>Sends Ctrl+C as the keyboard does: to every process of a console.</summary>
internal static class Interrupter
{
    public static bool Interrupt(uint process)
    {
        FreeConsole();
        return AttachConsole(process) && SetConsoleCtrlHandler(IntPtr.Zero, true) && GenerateConsoleCtrlEvent(0, 0);
    }

    [DllImport("kernel32")]
    private static extern bool FreeConsole();

    [DllImport("kernel32")]
    private static extern bool AttachConsole(uint process);

    [DllImport("kernel32")]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);

    [DllImport("kernel32")]
    private static extern bool GenerateConsoleCtrlEvent(uint kind, uint group);
}
