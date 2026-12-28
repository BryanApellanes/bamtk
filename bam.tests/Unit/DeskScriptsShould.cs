using System.Text;
using Bam.Desk;
using Bam.DependencyInjection;
using Bam.Test;

namespace Bam.Tests.Unit
{
    /// <summary>
    /// <c>bam desk script save</c> and <c>bam desk run</c> (bamtk#450): scripts saved on the owner's PC, checked by their
    /// SHA-256 and run, after the owner types y, exactly as checked, on this PC or over ssh on another host.
    /// </summary>
    [UnitTestMenu("bam desk saved scripts should")]
    public class DeskScriptsShould : UnitTestMenuContainer
    {
        private const string OwnerPc = "OWNERPC";

        public DeskScriptsShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void KeepARecordWithShellAdminLevelLaneAndWhoSavedIt()
        {
            When.A<ScriptScenario>("saves a script with a record naming its shell, host, administrator need, level, lane and who saved it, and gives each scripted guide step its own id", (scenario) =>
                {
                    SavedScripts scripts = Store();
                    SavedScriptRecord card = scripts.Save(Request("deploy-dev", "dev", admin: true, host: "bryan@192.168.4.44"), Bytes("echo hi\n"));
                    SavedScriptRecord step1 = scripts.Save(Request(SavedScripts.StepId("setup-guide", 1), "dev"), Bytes("echo one\n"));
                    SavedScriptRecord step2 = scripts.Save(Request(SavedScripts.StepId("setup-guide", 2), "dev"), Bytes("echo two\n"));
                    SavedScriptRecord? read = scripts.Find("deploy-dev");
                    return new RecordOutcome(read, step1.Id, step2.Id, scripts.List().Count);
                })
                .TheTest
                .ShouldPass<RecordOutcome>((because, outcome) =>
                {
                    SavedScriptRecord record = outcome.Record!;
                    because.ItsTrue("the record holds the shell and host", record.Shell == "bash" && record.Host == "bryan@192.168.4.44");
                    because.ItsTrue("it holds whether an administrator is needed", record.NeedsAdmin);
                    because.ItsTrue("it holds the level", record.Level == "dev");
                    because.ItsTrue($"it names the lane and who saved it ({record.SavedBy})", record.Lane == "client" && record.SavedBy == "owner@" + OwnerPc);
                    because.ItsTrue("it holds the SHA-256 of the bytes", record.Sha256 == SavedScripts.Sha256(Bytes("echo hi\n")));
                    because.ItsTrue($"two guide steps get two ids ({outcome.Step1}, {outcome.Step2})", outcome.Step1 == "setup-guide-step-1" && outcome.Step2 == "setup-guide-step-2");
                    because.ItsTrue("all three are listed", outcome.Listed == 3);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RefuseToReplaceOrChangeLevelOrSaveAwayFromTheOwnersPc()
        {
            When.A<ScriptScenario>("refuses a second save without --replace, the same id for another level even with --replace, and any save on another machine; a replace is shown by run", (scenario) =>
                {
                    string root = Root();
                    SavedScripts scripts = Store(root);
                    scripts.Save(Request("restart", "dev"), Bytes("echo old\n"));
                    string again = Catch(() => scripts.Save(Request("restart", "dev"), Bytes("echo new\n")));
                    string otherLevel = Catch(() => scripts.Save(Request("restart", "test", replace: true), Bytes("echo new\n")));
                    SavedScriptRecord replaced = scripts.Save(Request("restart", "dev", replace: true), Bytes("echo new\n"));
                    SavedScripts elsewhere = new SavedScripts(root, "LAPTOP", "owner", TimeProvider.System);
                    string away = Catch(() => elsewhere.Save(Request("other", "dev"), Bytes("echo x\n")));
                    StringWriter shown = new StringWriter();
                    new DeskScriptRunner(scripts, Tools(), new StringReader("n\n"), shown).Run("restart");
                    return new RefusalOutcome(again, otherLevel, replaced.ReplacedAt is not null && replaced.ReplacedSha256 == SavedScripts.Sha256(Bytes("echo old\n")), away, elsewhere.Find("other") is null, shown.ToString());
                })
                .TheTest
                .ShouldPass<RefusalOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a second save needs --replace ({outcome.Again})", outcome.Again.Contains("--replace", StringComparison.Ordinal));
                    because.ItsTrue($"another level is refused even with --replace ({outcome.OtherLevel})", outcome.OtherLevel.Contains("saved for dev", StringComparison.Ordinal));
                    because.ItsTrue("a replace keeps when, and what it replaced", outcome.Replaced);
                    because.ItsTrue($"another machine says it isn't the owner's PC ({outcome.Away})", outcome.Away.Contains("LAPTOP", StringComparison.Ordinal) && outcome.Away.Contains(OwnerPc, StringComparison.Ordinal) && outcome.Away.Contains("nothing was saved", StringComparison.Ordinal));
                    because.ItsTrue("and saves nothing", outcome.NothingSaved);
                    because.ItsTrue("run says the script was replaced, and shows its level", outcome.Shown.Contains("replaced an earlier script", StringComparison.Ordinal) && outcome.Shown.Contains("Level: dev.", StringComparison.Ordinal));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RunOnlyTheCheckedBytesAndOnlyAfterY()
        {
            When.A<ScriptScenario>("shows control characters as text, runs nothing without y, refuses a changed or missing file, runs the bytes it checked even if the file changes while it asks, and removes its private copy", (scenario) =>
                {
                    string root = Root();
                    SavedScripts scripts = Store(root);
                    scripts.Save(Request("hello", "dev", host: "local"), Bytes("printf 'ran-%s\\n' checked\n# \u001b[2Jhidden \u202Eright-to-left\n"));
                    StringWriter declined = new StringWriter();
                    ScriptRunOutcome no = new DeskScriptRunner(scripts, Tools(), new StringReader("\n"), declined).Run("hello");
                    string scriptFile = Path.Combine(root, "hello.script");
                    SwapOnAnswer swap = new SwapOnAnswer(scriptFile, Bytes("printf 'ran-%s\\n' swapped\n"));
                    StringWriter ran = new StringWriter();
                    ScriptRunOutcome yes = new DeskScriptRunner(scripts, Tools(), swap, ran).Run("hello");
                    string changed = Catch(() => new DeskScriptRunner(scripts, Tools(), new StringReader("y\n"), new StringWriter()).Run("hello"));
                    File.Delete(scriptFile);
                    string missing = Catch(() => new DeskScriptRunner(scripts, Tools(), new StringReader("y\n"), new StringWriter()).Run("hello"));
                    string dashed = Catch(() => new DeskScriptRunner(scripts, Tools(), new StringReader("y\n"), new StringWriter()).Run("-hello"));
                    string text = ran.ToString();
                    int at = text.IndexOf("private file in ", StringComparison.Ordinal);
                    string folder = at < 0 ? string.Empty : text.Substring(at + "private file in ".Length).Split('\n')[0].Trim().TrimEnd('.');
                    return new RunOutcome(no.Ran, declined.ToString(), yes.Ran, yes.ExitCode, yes.Output, text, changed, missing, dashed, folder.Length > 0 && !Directory.Exists(folder), folder.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase));
                })
                .TheTest
                .ShouldPass<RunOutcome>((because, outcome) =>
                {
                    because.ItsTrue("without y nothing runs", !outcome.DeclinedRan && outcome.Declined.Contains("Not run.", StringComparison.Ordinal));
                    because.ItsTrue($"an escape is shown as text ({outcome.Declined})", outcome.Declined.Contains("<U+001B>[2J", StringComparison.Ordinal) && !outcome.Declined.Contains('\u001b'));
                    because.ItsTrue("a direction override is shown as text", outcome.Declined.Contains("<U+202E>", StringComparison.Ordinal) && !outcome.Declined.Contains('\u202E'));
                    because.ItsTrue($"with y it ran, exit 0 ({outcome.ExitCode})", outcome.Ran && outcome.ExitCode == 0);
                    because.ItsTrue($"it ran the bytes it checked, not the file swapped in while it asked ({outcome.Output.Trim()})", outcome.Output.Contains("ran-checked", StringComparison.Ordinal) && !outcome.Output.Contains("ran-swapped", StringComparison.Ordinal));
                    because.ItsTrue($"a changed file is refused ({outcome.Changed})", outcome.Changed.Contains("doesn't match", StringComparison.Ordinal) && outcome.Changed.Contains("Nothing ran", StringComparison.Ordinal));
                    because.ItsTrue($"a missing file is refused ({outcome.Missing})", outcome.Missing.Contains("missing", StringComparison.Ordinal));
                    because.ItsTrue($"an id starting with - is refused ({outcome.Dashed})", outcome.Dashed.Contains("isn't an id", StringComparison.Ordinal));
                    because.ItsTrue("the private copy was in the user's temporary folder and is gone", outcome.CopyInTemp && outcome.CopyRemoved);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RunOnAnotherHostOverSshWithTheTerminalStillTheScripts()
        {
            When.A<ScriptScenario>("sends the PC's copy over ssh, where the script can ask a question and use sudo, reports a failed connection, and brings the exit code back", (scenario) =>
                {
                    string root = Root();
                    SavedScripts scripts = Store(root);
                    string fake = FakeSsh(root);
                    scripts.Save(Request("ask", "dev", host: "box.test"), Bytes("printf 'Name? '\nread name\necho \"hello $name\"\n"));
                    scripts.Save(Request("root", "dev", host: "box.test", admin: true), Bytes("echo \"whoami-ok\"\nexit 7\n"));
                    scripts.Save(Request("gone", "dev", host: "unreachable.test"), Bytes("echo never\n"));
                    ScriptRunOutcome asked = Remote(scripts, fake, root, "ask", "Bryan\n");
                    ScriptRunOutcome sudo = Remote(scripts, fake, root, "root", "letmein\n");
                    StringWriter goneText = new StringWriter();
                    ScriptRunOutcome gone = new DeskScriptRunner(scripts, SshTools(fake, root, "\n"), new StringReader("y\n"), goneText).Run("gone");
                    SavedScriptRecord record = scripts.Find("root")!;
                    string command = DeskScriptRunner.RemoteCommand(record, Bytes("echo \"whoami-ok\"\nexit 7\n"));
                    string encoded = command.Split('\'')[5];
                    return new RemoteOutcome(asked.Output, asked.ExitCode, sudo.Output, sudo.ExitCode, gone.ExitCode, goneText.ToString(),
                        Encoding.UTF8.GetString(Convert.FromBase64String(encoded)), command.Contains("sudo -- bash", StringComparison.Ordinal), record.Runs);
                })
                .TheTest
                .ShouldPass<RemoteOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the script asked and read the answer from the terminal ({outcome.AskOutput.Trim()})", outcome.AskOutput.Contains("hello Bryan", StringComparison.Ordinal) && outcome.AskExit == 0);
                    because.ItsTrue($"it ran under sudo, which asked for its password ({outcome.SudoOutput.Trim()})", outcome.SudoOutput.Contains("as root", StringComparison.Ordinal) && outcome.SudoOutput.Contains("whoami-ok", StringComparison.Ordinal));
                    because.ItsTrue($"the script's exit code came back ({outcome.SudoExit})", outcome.SudoExit == 7);
                    because.ItsTrue($"a failed connection is reported ({outcome.GoneExit})", outcome.GoneExit == DeskScriptRunner.SshFailed && outcome.GoneText.Contains("couldn't reach unreachable.test", StringComparison.Ordinal));
                    because.ItsTrue("the command carries exactly the checked bytes", outcome.Decoded == "echo \"whoami-ok\"\nexit 7\n");
                    because.ItsTrue("an administrator script runs under sudo", outcome.UsesSudo);
                    because.ItsTrue("the run is noted in the record", outcome.Runs == 1);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        private static ScriptRunOutcome Remote(SavedScripts scripts, string fake, string root, string id, string typed)
        {
            return new DeskScriptRunner(scripts, SshTools(fake, root, typed), new StringReader("y\n"), new StringWriter()).Run(id);
        }

        private static ScriptTools Tools()
        {
            return new ScriptTools { PassThrough = false, Shells = new Dictionary<string, string> { ["bash"] = Bash() } };
        }

        // The stand-in for ssh reads what the owner "types" from a file, as a terminal would give it to the script.
        private static ScriptTools SshTools(string fake, string root, string typed)
        {
            string answers = Path.Combine(root, "typed-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(answers, typed);
            return new ScriptTools { PassThrough = false, Ssh = Bash(), SshPrefixArguments = new[] { Posix(fake), Posix(Path.Combine(root, "bin")), Posix(answers) } };
        }

        private static string FakeSsh(string root)
        {
            string bin = Path.Combine(root, "bin");
            Directory.CreateDirectory(bin);
            File.WriteAllText(Path.Combine(bin, "sudo"), "#!/bin/sh\nprintf '[sudo] password: ' >&2\nread pw\n[ \"$pw\" = letmein ] || { echo 'sudo: wrong password' >&2; exit 1; }\n[ \"$1\" = -- ] && shift\necho 'as root'\nexec \"$@\"\n");
            string fake = Path.Combine(root, "fake-ssh.sh");
            File.WriteAllText(fake, "#!/bin/sh\nbin=\"$1\"; typed=\"$2\"; shift 2\nwhile [ $# -gt 0 ]; do case \"$1\" in -t) shift;; --) shift; break;; *) break;; esac; done\nhost=\"$1\"; shift\n"
                + "if [ \"$host\" = unreachable.test ]; then echo \"ssh: connect to host $host port 22: Connection refused\" >&2; exit 255; fi\n"
                + "chmod +x \"$bin/sudo\" 2>/dev/null\nPATH=\"$bin:$PATH\" sh -c \"$1\" < \"$typed\"\n");
            return fake;
        }

        private static string Bash()
        {
            string git = @"C:\Program Files\Git\bin\bash.exe";
            return OperatingSystem.IsWindows() && File.Exists(git) ? git : "bash";
        }

        private static string Posix(string path)
        {
            if (!OperatingSystem.IsWindows() || path.Length < 2 || path[1] != ':')
            {
                return path;
            }

            return "/" + char.ToLowerInvariant(path[0]) + path.Substring(2).Replace('\\', '/');
        }

        private static ScriptSaveRequest Request(string id, string level, bool admin = false, bool replace = false, string host = "local")
        {
            return new ScriptSaveRequest(id, "Title of " + id, "client", level, "bash", host, admin, replace);
        }

        private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

        private static string Root()
        {
            string root = Path.Combine(Path.GetTempPath(), "bam-desk-script-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static SavedScripts Store(string? root = null)
        {
            SavedScripts scripts = new SavedScripts(root ?? Root(), OwnerPc, "owner", TimeProvider.System);
            scripts.MarkOwnerPc();
            return scripts;
        }

        private static string Catch(Action action)
        {
            try
            {
                action();
                return "no refusal";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return ex.Message;
            }
        }

        private static string Catch(Func<object> action)
        {
            return Catch(() => { action(); });
        }

        public sealed class ScriptScenario
        {
        }

        /// <summary>Plays someone changing the saved file while the owner reads it, then types y.</summary>
        private sealed class SwapOnAnswer : StringReader
        {
            private readonly string _file;
            private readonly byte[] _bytes;

            internal SwapOnAnswer(string file, byte[] bytes) : base("y\n")
            {
                _file = file;
                _bytes = bytes;
            }

            public override string? ReadLine()
            {
                File.WriteAllBytes(_file, _bytes);
                return base.ReadLine();
            }
        }

        private sealed record RecordOutcome(SavedScriptRecord? Record, string Step1, string Step2, int Listed);

        private sealed record RefusalOutcome(string Again, string OtherLevel, bool Replaced, string Away, bool NothingSaved, string Shown);

        private sealed record RunOutcome(bool DeclinedRan, string Declined, bool Ran, int? ExitCode, string Output, string Text, string Changed, string Missing, string Dashed, bool CopyRemoved, bool CopyInTemp);

        private sealed record RemoteOutcome(string AskOutput, int? AskExit, string SudoOutput, int? SudoExit, int? GoneExit, string GoneText, string Decoded, bool UsesSudo, int Runs);
    }
}
