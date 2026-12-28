
using Bam.Console;
using Bam.DependencyInjection;

namespace Bam.Desk
{
    /// <summary>
    /// The <c>desk</c> menu: the session side of the owner desk (threeheadz-platform#16). A session makes its lane's
    /// signing key (bamtk#557), then posts and reads for its own lane through the desk's signed lane API, follows the
    /// desk's events, and saves the scripts the owner runs; the owner runs a saved script with <c>bam desk run &lt;id&gt;</c>
    /// (bamtk#450). Every lane command takes <c>--level</c> and prints the level, lane, key and desk it uses. Records go
    /// to stdout and everything else to stderr.
    /// </summary>
    [ConsoleMenu("desk", Description = "The owner desk: lane keys, posting and reading for a lane, watching, and saved scripts")]
    public class DeskMenuContainer : ConsoleMenuContainer
    {
        private const string Common = "--level=dev|test|production --lane=<lane> or --handle=<handle> [--host=<https origin>]";

        /// <summary>Makes the menu.</summary>
        /// <param name="serviceRegistry">The registry.</param>
        public DeskMenuContainer(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        /// <summary>What sends requests to the desk; tests put a stand-in here.</summary>
        public static Func<HttpMessageHandler> NetworkFactory { get; set; } = DeskApi.Network;

        /// <summary>Where <c>run</c> reads the owner's answer; tests put a reader here.</summary>
        public static Func<TextReader> InputFactory { get; set; } = () => System.Console.In;

        /// <inheritdoc />
        public override ServiceRegistry Configure(ServiceRegistry serviceRegistry)
        {
            return serviceRegistry;
        }

        /// <summary>
        /// Lets the copied card command <c>bam desk run &lt;id&gt;</c> reach <see cref="Run"/>: the one word after
        /// <c>desk run</c> becomes <c>--id=&lt;id&gt;</c>. Anything else is left as typed, so a word starting with '-' is
        /// still read as an option and refused, and two words are still refused.
        /// </summary>
        /// <param name="args">The command line.</param>
        /// <returns>The command line to broker.</returns>
        public static string[] NormalizeRun(string[] args)
        {
            if (args is { Length: 3 } && args[0] == "desk" && args[1] == "run" && !args[2].StartsWith('-') && !CommandHelp.IsHelpFlag(args[2]))
            {
                return new[] { "desk", "run", "--id=" + args[2] };
            }

            return args;
        }

        /// <summary><c>bam desk key create</c>: makes the lane's key for the level on this machine and prints its lanes-file entry.</summary>
        /// <param name="lane">The lane.</param>
        /// <param name="level">dev, test or production.</param>
        /// <param name="handle">The handle; <c>&lt;lane&gt;.&lt;machine&gt;.&lt;level&gt;</c> when left out.</param>
        /// <param name="replace">Replace a key the handle already has.</param>
        [ConsoleCommand("key-create", "Make a lane's desk signing key on this machine: --lane=<lane> --level=dev|test|production [--handle=<handle>] [--replace]")]
        public void KeyCreate(string lane, string level, string? handle, bool replace)
        {
            Keys().Create(lane, level, handle, replace);
        }

        /// <summary><c>bam desk key show</c>: prints the lanes-file entry of a key made earlier.</summary>
        /// <param name="level">dev, test or production.</param>
        /// <param name="lane">The lane, for the default handle.</param>
        /// <param name="handle">The handle.</param>
        [ConsoleCommand("key-show", "Show a desk signing key's lanes-file entry: --level=dev|test|production --lane=<lane> or --handle=<handle>")]
        public void KeyShow(string level, string? lane, string? handle)
        {
            Keys().Show(lane, level, handle);
        }

        /// <summary><c>bam desk mine</c>: the lane's own records, with their versions.</summary>
        [ConsoleCommand("mine", "List your lane's records and their versions: " + Common + " [--for=<lane>, the assistant only]")]
        public void Mine(string level, string? lane, string? handle, string? host, string? @for)
        {
            WithLane(level, lane, handle, host, commands => commands.MineAsync(@for));
        }

        /// <summary><c>bam desk status set</c>: writes a status item.</summary>
        [ConsoleCommand("status-set", "Post a Status item: " + Common + " --id=<id> --version=<0 or last read> --section=you|progress|queue|ready|done --title=<text> [--rank=<n>] [--tier=P0..P4] [--state=<text>] [--when=<text>] [--links=\"text|https://...;...\"] [--guide=<id>] [--alsoFor=<lane,lane>] [--for=<lane>]")]
        public void StatusSet(string level, string? lane, string? handle, string? host, string id, long version, string section, string title,
            int rank = 0, string? tier = null, string? state = null, string? when = null, string? links = null, string? guide = null, string? alsoFor = null, string? @for = null)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("status", id), DeskJson.Bytes(new StatusBody(
                DeskArguments.Version(version), Owner(commands, @for), DeskArguments.Section(section), rank, Text(title, "--title"), DeskArguments.Tier(tier, false), state, when,
                DeskArguments.Links(links), Optional(guide, "--guide"), DeskArguments.Lanes(alsoFor, "--alsoFor")))));
        }

        /// <summary><c>bam desk status remove</c>.</summary>
        [ConsoleCommand("status-remove", "Remove a Status item: " + Common + " --id=<id> --version=<last read>")]
        public void StatusRemove(string level, string? lane, string? handle, string? host, string id, long version)
        {
            Remove(level, lane, handle, host, "status", id, version);
        }

        /// <summary><c>bam desk reminder set</c>.</summary>
        [ConsoleCommand("reminder-set", "Post a reminder: " + Common + " --id=<id> --version=<0 or last read> --title=<text> [--rank=<n>] [--when=<text>] [--url=<https>] [--label=<text>] [--guide=<id>] [--for=<lane>]")]
        public void ReminderSet(string level, string? lane, string? handle, string? host, string id, long version, string title,
            int rank = 0, string? when = null, string? url = null, string? label = null, string? guide = null, string? @for = null)
        {
            if (url is not null)
            {
                DeskArguments.Links("link|" + url);
            }

            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("reminders", id), DeskJson.Bytes(new ReminderBody(
                DeskArguments.Version(version), Owner(commands, @for), rank, Text(title, "--title"), when, url, label, Optional(guide, "--guide")))));
        }

        /// <summary><c>bam desk reminder remove</c>.</summary>
        [ConsoleCommand("reminder-remove", "Remove a reminder: " + Common + " --id=<id> --version=<last read>")]
        public void ReminderRemove(string level, string? lane, string? handle, string? host, string id, long version)
        {
            Remove(level, lane, handle, host, "reminders", id, version);
        }

        /// <summary><c>bam desk guide set</c>: writes a guide read from a JSON file.</summary>
        [ConsoleCommand("guide-set", "Post a guide from a JSON file (title, why, when, note, steps with text, links and script): " + Common + " --id=<id> --version=<0 or last read> --file=<guide.json> [--for=<lane>]")]
        public void GuideSet(string level, string? lane, string? handle, string? host, string id, long version, string file, string? @for = null)
        {
            GuideBody read = DeskJson.Read<GuideBody>(File.ReadAllText(file)) ?? throw new ArgumentException($"{file} isn't a guide: a JSON object with title, why and steps.");
            if (string.IsNullOrWhiteSpace(read.Title) || read.Steps is not { Count: > 0 })
            {
                throw new ArgumentException($"{file} needs a title and at least one step.");
            }

            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("guides", id),
                DeskJson.Bytes(read with { Version = DeskArguments.Version(version), Lane = Owner(commands, @for) })));
        }

        /// <summary><c>bam desk guide remove</c>.</summary>
        [ConsoleCommand("guide-remove", "Remove a guide: " + Common + " --id=<id> --version=<last read>")]
        public void GuideRemove(string level, string? lane, string? handle, string? host, string id, long version)
        {
            Remove(level, lane, handle, host, "guides", id, version);
        }

        /// <summary><c>bam desk lane set</c>: writes the lane's own page.</summary>
        [ConsoleCommand("lane-set", "Post your lane's page: " + Common + " --version=<0 or last read> --holds=<text> --now=<text> [--queue=\"a;b\"] [--note=<text>] [--for=<lane>]")]
        public void LaneSet(string level, string? lane, string? handle, string? host, long version, string holds, string now, string? queue = null, string? note = null, string? @for = null)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, "lane", DeskJson.Bytes(new LaneBody(
                DeskArguments.Version(version), Owner(commands, @for), Text(holds, "--holds"), Text(now, "--now"), DeskArguments.List(queue, ';'), note))));
        }

        /// <summary><c>bam desk summary set</c>: the assistant posts a summary card.</summary>
        [ConsoleCommand("summary-set", "Post a summary card (the assistant): " + Common + " --id=<id> --version=<0 or last read> --title=<text> --asOf=<yyyy-mm-dd> --points=\"a;b\" [--rank=<n>] [--links=\"text|https://...\"]")]
        public void SummarySet(string level, string? lane, string? handle, string? host, string id, long version, string title, string asOf, string points, int rank = 0, string? links = null)
        {
            if (!DateOnly.TryParseExact(asOf, "yyyy-MM-dd", out DateOnly date))
            {
                throw new ArgumentException("--asOf is a date: yyyy-mm-dd.");
            }

            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("summary", id), DeskJson.Bytes(new SummaryBody(
                DeskArguments.Version(version), rank, Text(title, "--title"), date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                DeskArguments.List(points, ';'), DeskArguments.Links(links)))));
        }

        /// <summary><c>bam desk summary remove</c>.</summary>
        [ConsoleCommand("summary-remove", "Remove a summary card (the assistant): " + Common + " --id=<id> --version=<last read>")]
        public void SummaryRemove(string level, string? lane, string? handle, string? host, string id, long version)
        {
            Remove(level, lane, handle, host, "summary", id, version);
        }

        /// <summary><c>bam desk ask</c>: asks the owner a question, from options or from a JSON file.</summary>
        [ConsoleCommand("ask", "Ask the owner: " + Common + " --id=<id> --version=<0 or last read> and either --file=<question.json> or --tier=P0..P4 --text=<question> --options=\"a=Approve*;b=Wait\" --blocks=<what waits> --ref=<repo#N> [--context=<text>] [--guide=<id>] [--many] [--alsoFor=<lane,lane>] [--links=...] [--production] [--for=<lane>]")]
        public void Ask(string level, string? lane, string? handle, string? host, string id, long version, string? file = null, string? tier = null, string? text = null,
            string? options = null, string? blocks = null, string? @ref = null, string? context = null, string? guide = null, bool many = false, string? alsoFor = null,
            string? links = null, bool production = false, string? @for = null)
        {
            QuestionBody? fromFile = null;
            if (file is not null)
            {
                fromFile = DeskJson.Read<QuestionBody>(File.ReadAllText(file)) ?? throw new ArgumentException($"{file} isn't a question: a JSON object with tier, text, options, blocks and ref.");
                DeskArguments.Tier(fromFile.Tier, true);
                if (fromFile.Options is not { Count: >= 2 })
                {
                    throw new ArgumentException($"{file} needs at least two options.");
                }
            }

            WithLane(level, lane, handle, host, commands =>
            {
                QuestionBody body = fromFile is not null
                    ? fromFile with { Version = DeskArguments.Version(version), Lane = Owner(commands, @for) }
                    : new QuestionBody(DeskArguments.Version(version), Owner(commands, @for), DeskArguments.Tier(tier, true)!, Text(text, "--text"), DeskArguments.Options(options),
                        Text(blocks, "--blocks"), Text(@ref, "--ref"), context, Optional(guide, "--guide"), many, DeskArguments.Lanes(alsoFor, "--alsoFor"), DeskArguments.Links(links), null, production);
                return commands.WriteAsync(HttpMethod.Post, Route("questions", id), DeskJson.Bytes(body));
            });
        }

        /// <summary><c>bam desk withdraw</c>: withdraws an open question.</summary>
        [ConsoleCommand("withdraw", "Withdraw an open question: " + Common + " --id=<id> --version=<last read>")]
        public void Withdraw(string level, string? lane, string? handle, string? host, string id, long version)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("questions", id) + "/withdraw", DeskJson.Bytes(new VersionBody(DeskArguments.Version(version)))));
        }

        /// <summary><c>bam desk result</c>: records what came of an answer.</summary>
        [ConsoleCommand("result", "Record what came of an answer: " + Common + " --id=<id> --version=<last read> --text=<result>")]
        public void Result(string level, string? lane, string? handle, string? host, string id, long version, string text)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("questions", id) + "/result", DeskJson.Bytes(new TextBody(DeskArguments.Version(version), Text(text, "--text")))));
        }

        /// <summary><c>bam desk picked-up</c>: marks an answer picked up; the assistant uses it after passing an answer on.</summary>
        [ConsoleCommand("picked-up", "Mark an answer picked up (the assistant, after passing it on): " + Common + " --id=<id> --version=<last read>")]
        public void PickedUp(string level, string? lane, string? handle, string? host, string id, long version)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("questions", id) + "/picked-up", DeskJson.Bytes(new VersionBody(DeskArguments.Version(version)))));
        }

        /// <summary><c>bam desk answers</c>: the new answers, each with what it can't start.</summary>
        [ConsoleCommand("answers", "Read the owner's new answers; your own lane's are marked picked up: " + Common)]
        public void Answers(string level, string? lane, string? handle, string? host)
        {
            WithLane(level, lane, handle, host, commands => commands.AnswersAsync());
        }

        /// <summary><c>bam desk inbox</c>: the owner's new notes, for the assistant.</summary>
        [ConsoleCommand("inbox", "Read the owner's new notes (the assistant): " + Common)]
        public void Inbox(string level, string? lane, string? handle, string? host)
        {
            WithLane(level, lane, handle, host, commands => commands.InboxAsync());
        }

        /// <summary><c>bam desk inbox reply</c>.</summary>
        [ConsoleCommand("inbox-reply", "Reply to a note (the assistant): " + Common + " --id=<id> --version=<last read> --text=<reply>")]
        public void InboxReply(string level, string? lane, string? handle, string? host, string id, long version, string text)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("inbox", id) + "/reply", DeskJson.Bytes(new TextBody(DeskArguments.Version(version), Text(text, "--text")))));
        }

        /// <summary><c>bam desk inbox seen</c>.</summary>
        [ConsoleCommand("inbox-seen", "Mark a note seen (the assistant): " + Common + " --id=<id> --version=<last read>")]
        public void InboxSeen(string level, string? lane, string? handle, string? host, string id, long version)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("inbox", id) + "/state", DeskJson.Bytes(new StateBody(DeskArguments.Version(version), "seen"))));
        }

        /// <summary><c>bam desk inbox done</c>.</summary>
        [ConsoleCommand("inbox-done", "Mark a note done (the assistant): " + Common + " --id=<id> --version=<last read>")]
        public void InboxDone(string level, string? lane, string? handle, string? host, string id, long version)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Post, Route("inbox", id) + "/state", DeskJson.Bytes(new StateBody(DeskArguments.Version(version), "done"))));
        }

        /// <summary><c>bam desk watch</c>: follows the desk's events until stopped, resuming after a drop.</summary>
        [ConsoleCommand("watch", "Follow the desk's events, reading new answers (and notes, for the assistant) as they come; reconnects and resumes: " + Common)]
        public void Watch(string level, string? lane, string? handle, string? host)
        {
            using CancellationTokenSource stop = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (sender, args) =>
            {
                args.Cancel = true;
                stop.Cancel();
            };
            System.Console.CancelKeyPress += cancel;
            try
            {
                WithLane(level, lane, handle, host, commands => new DeskWatch(commands).RunAsync(stop.Token));
            }
            finally
            {
                System.Console.CancelKeyPress -= cancel;
            }
        }

        /// <summary><c>bam desk script save</c>: saves a script on the owner's PC for <c>bam desk run</c>.</summary>
        [ConsoleCommand("script-save", "Save a card's script on the owner's PC: --file=<script> --level=dev|test|production --lane=<lane> --title=<text> --shell=bash|sh|pwsh|powershell|cmd --host=local|<ssh host> and --id=<card id> or --guide=<id> --step=<n> [--admin] [--replace]")]
        public void ScriptSave(string file, string level, string lane, string title, string shell, string host, string? id = null, string? guide = null, int? step = null, bool admin = false, bool replace = false)
        {
            if ((id is null) == (guide is null) || (guide is null) != (step is null))
            {
                throw new ArgumentException("Name the script with --id=<card id>, or with --guide=<guide id> --step=<n> for a guide step.");
            }

            string scriptId = id ?? SavedScripts.StepId(guide!, step!.Value);
            SavedScripts scripts = Scripts();
            SavedScriptRecord record = scripts.Save(new ScriptSaveRequest(scriptId, title, lane, level, shell, host, admin, replace), File.ReadAllBytes(file));
            System.Console.Error.WriteLine($"Level: {record.Level}. Lane: {record.Lane}.");
            System.Console.Error.WriteLine($"{(record.ReplacedAt is null ? "Saved" : "Replaced")} {record.Id} in {scripts.Root}: {record.Bytes} bytes, SHA-256 {record.Sha256}. The card's command is: bam desk run {record.Id}");
            System.Console.Out.WriteLine(record.Id);
        }

        /// <summary><c>bam desk script owner</c>: shows, or with <c>--mark</c> sets, which machine is the owner's PC.</summary>
        [ConsoleCommand("script-owner", "Show which machine is the owner's PC, where scripts are saved; --mark names this machine (run it on the owner's PC)")]
        public void ScriptOwner(bool mark)
        {
            SavedScripts scripts = Scripts();
            if (mark)
            {
                System.Console.Out.WriteLine($"Named {scripts.MarkOwnerPc()} as the owner's PC.");
                return;
            }

            System.Console.Out.WriteLine(scripts.OwnerPc is string owner ? $"The owner's PC is {owner}; this is {scripts.Machine}." : $"No machine is named as the owner's PC; this is {scripts.Machine}.");
        }

        /// <summary><c>bam desk run &lt;id&gt;</c>: runs a saved script after showing it and asking; without an id, lists them.</summary>
        /// <param name="id">The script's id, as the card shows it.</param>
        [ConsoleCommand("run", "Run a script saved on this PC after you've read it and typed y: bam desk run <id>. Without an id, lists the saved scripts.")]
        public void Run(string? id)
        {
            DeskScriptRunner runner = new DeskScriptRunner(Scripts(), new ScriptTools(), InputFactory(), System.Console.Out);
            if (id is null)
            {
                runner.List();
                return;
            }

            ScriptRunOutcome outcome = runner.Run(id);
            if (outcome.Ran && outcome.ExitCode != 0)
            {
                throw new InvalidOperationException($"{outcome.Id} finished with exit code {outcome.ExitCode}.");
            }
        }

        private static void WithLane<T>(string level, string? lane, string? handle, string? host, Func<DeskLaneCommands, Task<T>> action)
        {
            string checkedLevel = DeskLevel.Parse(level);
            DeskPlace place = new DeskPlace(DeskPlace.DefaultRoot, checkedLevel);
            Uri desk = place.Host(host);
            using DeskSigner signer = Keys().Open(lane, checkedLevel, handle);
            using HttpMessageHandler network = NetworkFactory();
            using DeskApi api = new DeskApi(signer, desk, network, TimeProvider.System);
            DeskLaneCommands commands = new DeskLaneCommands(api, place, System.Console.Out, System.Console.Error);
            commands.Announce();
            action(commands).GetAwaiter().GetResult();
        }

        private static void Remove(string level, string? lane, string? handle, string? host, string kind, string id, long version)
        {
            WithLane(level, lane, handle, host, commands => commands.WriteAsync(HttpMethod.Delete, Route(kind, id), DeskJson.Bytes(new VersionBody(DeskArguments.Version(version)))));
        }

        private static string Route(string kind, string id)
        {
            return kind + "/" + DeskIds.Require(id, "--id");
        }

        // The lane a record is written for: the key's own, or for the assistant another named with --for. The desk decides
        // from the key whether that's allowed.
        private static string Owner(DeskLaneCommands commands, string? forLane)
        {
            return forLane is null ? commands.Api.Signer.Lane : DeskIds.Require(forLane, "--for");
        }

        private static string? Optional(string? id, string option)
        {
            return id is null ? null : DeskIds.Require(id, option);
        }

        private static string Text(string? text, string option)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException($"{option} needs some text.");
            }

            return text;
        }

        private static DeskKeys Keys()
        {
            return new DeskKeys(DeskKeys.DefaultRoot, Environment.MachineName, System.Console.Out, System.Console.Error);
        }

        private static SavedScripts Scripts()
        {
            return new SavedScripts(SavedScripts.DefaultRoot, Environment.MachineName, Environment.UserName, TimeProvider.System);
        }
    }
}
