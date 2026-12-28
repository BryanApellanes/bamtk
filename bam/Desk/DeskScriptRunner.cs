using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bam.Command;

namespace Bam.Desk
{
    /// <summary>
    /// <c>bam desk run &lt;id&gt;</c>: runs a script saved on the owner's PC, and only that. It reads the saved bytes
    /// once, checks them against the record's SHA-256, shows the record and the script (control characters as text),
    /// waits for the owner to type <c>y</c>, and runs exactly those bytes: from a private temporary file it removes
    /// afterwards on this PC, or over the PC's own <c>ssh</c> on another host, where the bytes travel on the command line
    /// and the script still has the terminal for its questions and <c>sudo</c>. Nothing is ever taken from the desk, and
    /// there's no way to skip the question.
    /// </summary>
    public sealed class DeskScriptRunner
    {
        /// <summary>The exit code <c>ssh</c> gives when it can't connect.</summary>
        public const int SshFailed = 255;

        /// <summary>Makes the runner.</summary>
        /// <param name="scripts">The saved scripts.</param>
        /// <param name="tools">The programs it starts.</param>
        /// <param name="input">Where the owner's answer is read from.</param>
        /// <param name="output">Where the record, script and steps are printed.</param>
        public DeskScriptRunner(SavedScripts scripts, ScriptTools tools, TextReader input, TextWriter output)
        {
            Scripts = scripts ?? throw new ArgumentNullException(nameof(scripts));
            Tools = tools ?? throw new ArgumentNullException(nameof(tools));
            Input = input ?? throw new ArgumentNullException(nameof(input));
            Output = output ?? throw new ArgumentNullException(nameof(output));
        }

        /// <summary>The saved scripts.</summary>
        public SavedScripts Scripts { get; }

        /// <summary>The programs it starts.</summary>
        public ScriptTools Tools { get; }

        /// <summary>Where the owner's answer is read from.</summary>
        public TextReader Input { get; }

        /// <summary>Where everything is printed.</summary>
        public TextWriter Output { get; }

        /// <summary>Lists the saved scripts: <c>bam desk run</c> without an id.</summary>
        /// <returns>The records.</returns>
        public IReadOnlyList<SavedScriptRecord> List()
        {
            IReadOnlyList<SavedScriptRecord> records = Scripts.List();
            if (records.Count == 0)
            {
                Output.WriteLine($"No scripts are saved on this PC ({Scripts.Root}).");
            }

            foreach (SavedScriptRecord record in records)
            {
                string ran = record.Runs == 0 ? "never run" : $"ran {record.Runs.ToString(CultureInfo.InvariantCulture)} time(s)";
                Output.WriteLine($"{record.Id}  {DeskText.Line(record.Title)}  ({record.Level}, {record.Lane}, {record.Host}, {ran})");
            }

            if (records.Count > 0)
            {
                Output.WriteLine("Run one with: bam desk run <id>");
            }

            return records;
        }

        /// <summary>Checks, shows and, once the owner types y, runs a saved script.</summary>
        /// <param name="id">The id, as the card shows it.</param>
        /// <returns>What happened.</returns>
        /// <exception cref="ArgumentException">The id isn't one id under the desk's rule, or starts with '-'.</exception>
        /// <exception cref="InvalidOperationException">The script is missing or changed.</exception>
        public ScriptRunOutcome Run(string? id)
        {
            string checkedId = DeskIds.Require(id, "The script id");
            CheckedScript script = Scripts.Open(checkedId);
            SavedScriptRecord record = script.Record;
            Show(script);
            Output.Write("Run it? Type y and press Enter (anything else stops): ");
            Output.Flush();
            string? answer = Input.ReadLine();
            if (!string.Equals(answer?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
            {
                Output.WriteLine("Not run.");
                return new ScriptRunOutcome(record.Id, false, null, string.Empty);
            }

            ScriptLaunch launch = SavedScripts.IsLocal(record.Host) ? LocalLaunch(record, script.Bytes) : RemoteLaunch(record, script.Bytes);
            try
            {
                int step = 1;
                if (launch.TemporaryFolder is not null)
                {
                    Output.WriteLine($"{step++}. Wrote the checked bytes to a private file in {launch.TemporaryFolder}.");
                }

                Output.WriteLine(SavedScripts.IsLocal(record.Host)
                    ? $"{step++}. Running it with {record.Shell}{(record.NeedsAdmin ? " as an administrator" : string.Empty)} on this PC."
                    : $"{step++}. Sending this PC's copy to {record.Host} over ssh and running it with {record.Shell}{(record.NeedsAdmin ? " under sudo" : string.Empty)}.");
                ProcessCommandRunner runner = new ProcessCommandRunner { PassThrough = Tools.PassThrough };
                IBrokeredCommandRunResult result = runner.Run(new ProcessCommand("run", launch.Executable), new[] { "run" }.Concat(launch.Arguments).ToArray());
                int exitCode = result is IExitCodeRunResult withCode ? withCode.ExitCode : (result.Success ? 0 : 1);
                string captured = result is ProcessCommandExecutionResult process ? process.StandardOutput : string.Empty;
                if (!Tools.PassThrough && captured.Length > 0)
                {
                    foreach (string line in DeskText.Lines(captured.TrimEnd('\n', '\r'), "   "))
                    {
                        Output.WriteLine(line);
                    }
                }

                if (!SavedScripts.IsLocal(record.Host) && exitCode == SshFailed)
                {
                    Output.WriteLine($"{step++}. ssh couldn't reach {record.Host}, or the connection dropped (exit {SshFailed}).");
                }

                Output.WriteLine($"{step}. Finished with exit code {exitCode.ToString(CultureInfo.InvariantCulture)}.");
                Scripts.NoteRun(record, exitCode);
                return new ScriptRunOutcome(record.Id, true, exitCode, captured);
            }
            finally
            {
                if (launch.TemporaryFolder is not null)
                {
                    RemoveFolder(launch.TemporaryFolder, launch.TemporaryFile!);
                    Output.WriteLine("The private copy was removed.");
                }
            }
        }

        /// <summary>
        /// The command run on another host: makes a private folder, decodes the checked bytes into it from base64 (the
        /// only characters on the command line besides the fixed parts), runs the file, and removes it when the shell
        /// exits, keeping the script's exit code. The script's standard input stays the terminal.
        /// </summary>
        /// <param name="record">The record.</param>
        /// <param name="bytes">The checked bytes.</param>
        /// <returns>The POSIX shell command.</returns>
        public static string RemoteCommand(SavedScriptRecord record, byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentNullException.ThrowIfNull(bytes);
            bool powershell = record.Shell is "pwsh" or "powershell";
            if (record.Shell == "cmd")
            {
                throw new InvalidOperationException($"{record.Id} is a cmd script for {record.Host}; cmd scripts run only on this PC.");
            }

            string file = powershell ? "\"$d/script.ps1\"" : "\"$d/script.sh\"";
            string run = powershell ? $"{record.Shell} -NoProfile -File {file}" : $"{record.Shell} {file}";
            string sudo = record.NeedsAdmin ? "sudo -- " : string.Empty;
            return "umask 077; d=$(mktemp -d) || exit 97; "
                + $"trap 'rm -f {file}; rmdir \"$d\"' EXIT; "
                + $"printf '%s' '{Convert.ToBase64String(bytes)}' | base64 -d > {file} || exit 98; "
                + sudo + run;
        }

        private void Show(CheckedScript script)
        {
            SavedScriptRecord record = script.Record;
            Output.WriteLine($"Script {record.Id}: {DeskText.Line(record.Title)}");
            Output.WriteLine($"  Level: {record.Level}. Lane: {record.Lane}. Saved by {DeskText.Line(record.SavedBy)} on {record.SavedAt.ToString("u", CultureInfo.InvariantCulture)}.");
            Output.WriteLine($"  Runs on: {(SavedScripts.IsLocal(record.Host) ? "this PC" : record.Host)}, with {record.Shell}{(record.NeedsAdmin ? (SavedScripts.IsLocal(record.Host) ? ", as an administrator" : ", under sudo") : string.Empty)}.");
            Output.WriteLine(record.Runs == 0
                ? "  It hasn't run before."
                : $"  It has run {record.Runs.ToString(CultureInfo.InvariantCulture)} time(s), last on {record.LastRunAt?.ToString("u", CultureInfo.InvariantCulture)} with exit code {record.LastExitCode?.ToString(CultureInfo.InvariantCulture)}.");
            if (record.ReplacedAt is DateTimeOffset replaced)
            {
                Output.WriteLine($"  It replaced an earlier script saved under {record.Id}, on {replaced.ToString("u", CultureInfo.InvariantCulture)}.");
            }

            Output.WriteLine($"  SHA-256 {record.Sha256} matches the saved file. Characters that can't be shown are written as <U+XXXX>.");
            Output.WriteLine("  ----");
            foreach (string line in DeskText.Visible(Encoding.UTF8.GetString(script.Bytes)))
            {
                Output.WriteLine("  " + line);
            }

            Output.WriteLine("  ----");
        }

        private ScriptLaunch RemoteLaunch(SavedScriptRecord record, byte[] bytes)
        {
            List<string> arguments = new List<string>(Tools.SshPrefixArguments) { "-t", "--", record.Host, RemoteCommand(record, bytes) };
            return new ScriptLaunch(Tools.Ssh, arguments, null, null);
        }

        private ScriptLaunch LocalLaunch(SavedScriptRecord record, byte[] bytes)
        {
            string folder = Path.Combine(Path.GetTempPath(), "bam-desk-run-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)));
            if (OperatingSystem.IsWindows())
            {
                // The user's own temporary folder, which only they (and administrators) can read.
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            string extension = record.Shell switch
            {
                "pwsh" or "powershell" => ".ps1",
                "cmd" => ".cmd",
                _ => ".sh",
            };
            string file = Path.Combine(folder, "script" + extension);
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (FileStream stream = new FileStream(file, options))
            {
                stream.Write(bytes);
            }

            string shell = Tools.ShellPath(record.Shell);
            List<string> shellArguments = record.Shell switch
            {
                "pwsh" or "powershell" => new List<string> { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file },
                "cmd" => new List<string> { "/d", "/c", file },
                // Git Bash on Windows reads C:/... more reliably than C:\...
                _ => new List<string> { OperatingSystem.IsWindows() ? file.Replace('\\', '/') : file },
            };
            if (!record.NeedsAdmin)
            {
                return new ScriptLaunch(shell, shellArguments, folder, file);
            }

            if (!OperatingSystem.IsWindows())
            {
                return new ScriptLaunch("sudo", new[] { "--", shell }.Concat(shellArguments).ToList(), folder, file);
            }

            // Windows has no sudo to rely on: start the shell elevated through UAC, wait for it and pass its exit code on.
            string list = string.Join(",", shellArguments.Select(Quote));
            string elevate = $"$p = Start-Process -FilePath {Quote(shell)} -ArgumentList {list} -Verb RunAs -Wait -PassThru; exit $p.ExitCode";
            return new ScriptLaunch(Tools.ShellPath("powershell"), new List<string> { "-NoProfile", "-Command", elevate }, folder, file);
        }

        private static string Quote(string value)
        {
            return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
        }

        private static void RemoveFolder(string folder, string file)
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }

                Directory.Delete(folder, false);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The programs <see cref="DeskScriptRunner"/> starts. Tests point them at stand-ins.</summary>
    public sealed class ScriptTools
    {
        /// <summary>The PC's own <c>ssh</c>.</summary>
        public string Ssh { get; init; } = "ssh";

        /// <summary>Arguments put before ssh's own, for a stand-in started through another program.</summary>
        public IReadOnlyList<string> SshPrefixArguments { get; init; } = Array.Empty<string>();

        /// <summary>Paths for shells, by name; a shell not named here is found on PATH.</summary>
        public IReadOnlyDictionary<string, string> Shells { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Whether the script shares the console (true when the owner runs it) or has its output captured (tests).</summary>
        public bool PassThrough { get; init; } = true;

        /// <summary>The program for a shell.</summary>
        /// <param name="shell">The shell.</param>
        /// <returns>Its path, or its name to find on PATH.</returns>
        public string ShellPath(string shell)
        {
            if (Shells.TryGetValue(shell, out string? path))
            {
                return path;
            }

            return shell == "cmd" ? "cmd.exe" : shell;
        }
    }

    /// <summary>What to start.</summary>
    /// <param name="Executable">The program.</param>
    /// <param name="Arguments">Its arguments, one entry each.</param>
    /// <param name="TemporaryFolder">The private folder holding the copy, for a run on this PC.</param>
    /// <param name="TemporaryFile">The copy.</param>
    public sealed record ScriptLaunch(string Executable, IReadOnlyList<string> Arguments, string? TemporaryFolder, string? TemporaryFile);

    /// <summary>What <see cref="DeskScriptRunner.Run"/> did.</summary>
    /// <param name="Id">The script's id.</param>
    /// <param name="Ran">Whether it ran: false when the owner didn't type y.</param>
    /// <param name="ExitCode">How it ended, when it ran.</param>
    /// <param name="Output">What it printed, when captured.</param>
    public sealed record ScriptRunOutcome(string Id, bool Ran, int? ExitCode, string Output);
}
