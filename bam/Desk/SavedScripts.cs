using System.Security.Cryptography;
using System.Text.Json;

namespace Bam.Desk
{
    /// <summary>
    /// The scripts saved on the owner's PC for <c>bam desk run</c> (owner desk design, "Commands you run"): each script's
    /// exact bytes, and beside them its record (<see cref="SavedScriptRecord"/>). Nothing here ever comes from the desk.
    /// A session saves a script with <c>bam desk script save</c>; the owner runs it with <c>bam desk run &lt;id&gt;</c>.
    /// </summary>
    /// <remarks>
    /// Saving refuses on a machine other than the owner's PC (named in the <c>owner-pc</c> file beside the scripts),
    /// refuses to replace a saved script unless told, and refuses the same id for another level, even when told.
    /// </remarks>
    public sealed class SavedScripts
    {
        /// <summary>The environment variable that moves the folder from <c>~/.bam/desk/scripts</c>.</summary>
        public const string RootVariable = "BAM_DESK_SCRIPTS";

        /// <summary>The largest script, in bytes. A script for another host travels on the <c>ssh</c> command line.</summary>
        public const int MaxBytes = 16 * 1024;

        /// <summary>The shells a script can be saved for.</summary>
        public static readonly IReadOnlyList<string> Shells = new[] { "bash", "sh", "pwsh", "powershell", "cmd" };

        /// <summary>The host value for a script that runs on the owner's PC itself.</summary>
        public const string LocalHost = "local";

        private const string ScriptSuffix = ".script";
        private const string RecordSuffix = ".json";
        private const string OwnerPcFile = "owner-pc";
        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions(DeskJson.Options) { WriteIndented = true };

        /// <summary>Makes the store.</summary>
        /// <param name="root">The folder the scripts and records are kept in.</param>
        /// <param name="machine">This machine's name.</param>
        /// <param name="user">The user saving, for the record.</param>
        /// <param name="clock">The clock records are dated by.</param>
        public SavedScripts(string root, string machine, string user, TimeProvider clock)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            Root = Path.GetFullPath(root);
            Machine = machine ?? throw new ArgumentNullException(nameof(machine));
            User = user ?? throw new ArgumentNullException(nameof(user));
            Clock = clock ?? throw new ArgumentNullException(nameof(clock));
        }

        /// <summary><see cref="RootVariable"/> when it's set, otherwise <c>~/.bam/desk/scripts</c>.</summary>
        public static string DefaultRoot
        {
            get
            {
                string? configured = Environment.GetEnvironmentVariable(RootVariable);
                return string.IsNullOrWhiteSpace(configured) ? Path.Combine(BamProfile.Path, "desk", "scripts") : configured;
            }
        }

        /// <summary>The folder.</summary>
        public string Root { get; }

        /// <summary>This machine's name.</summary>
        public string Machine { get; }

        /// <summary>The user saving.</summary>
        public string User { get; }

        /// <summary>The clock.</summary>
        public TimeProvider Clock { get; }

        /// <summary>The machine named as the owner's PC, or null when none is.</summary>
        public string? OwnerPc
        {
            get
            {
                string path = Path.Combine(Root, OwnerPcFile);
                string? name = File.Exists(path) ? File.ReadAllText(path).Trim() : null;
                return string.IsNullOrEmpty(name) ? null : name;
            }
        }

        /// <summary>Whether this machine is the owner's PC.</summary>
        public bool IsOwnerPc => OwnerPc is string owner && string.Equals(owner, Machine, StringComparison.OrdinalIgnoreCase);

        /// <summary>Names this machine as the owner's PC: <c>bam desk script owner --mark</c>, run once on the owner's PC.</summary>
        /// <returns>The machine's name.</returns>
        public string MarkOwnerPc()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(Path.Combine(Root, OwnerPcFile), Machine);
            return Machine;
        }

        /// <summary>The id a guide step's script is saved under: <c>&lt;guide&gt;-step-&lt;n&gt;</c>, so each step has its own.</summary>
        /// <param name="guide">The guide's id.</param>
        /// <param name="step">The step's number, from 1.</param>
        /// <returns>The id.</returns>
        public static string StepId(string guide, int step)
        {
            if (step < 1)
            {
                throw new ArgumentException("--step counts from 1.");
            }

            return DeskIds.Require($"{DeskIds.Require(guide, "--guide")}-step-{step}", "The step's script id");
        }

        /// <summary>Saves a script and its record.</summary>
        /// <param name="request">What to save.</param>
        /// <param name="bytes">The script's exact bytes.</param>
        /// <returns>The record saved, and whether it replaced one.</returns>
        /// <exception cref="ArgumentException">The id, lane, level, shell or host isn't valid, or the script is empty or too large.</exception>
        /// <exception cref="InvalidOperationException">This isn't the owner's PC; the id is saved for another level; or it's saved and <c>Replace</c> wasn't asked for.</exception>
        public SavedScriptRecord Save(ScriptSaveRequest request, byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(bytes);
            string id = DeskIds.Require(request.Id, "--id");
            string level = DeskLevel.Parse(request.Level);
            string lane = DeskIds.Require(request.Lane, "--lane");
            string shell = Shell(request.Shell);
            string host = Host(request.Host);
            if (string.IsNullOrWhiteSpace(request.Title))
            {
                throw new ArgumentException("Give the script a --title: the owner sees it before it runs.");
            }

            if (bytes.Length == 0 || bytes.Length > MaxBytes)
            {
                throw new ArgumentException($"A saved script is 1 to {MaxBytes} bytes; this one is {bytes.Length}.");
            }

            if (!IsOwnerPc)
            {
                string named = OwnerPc is string owner ? $"the owner's PC is {owner}" : "no machine is named as the owner's PC (bam desk script owner --mark, run on the owner's PC, names it)";
                throw new InvalidOperationException($"This is {Machine}, and {named}. bam desk run runs scripts only from the owner's PC, so nothing was saved here. Save it from a session on the owner's PC.");
            }

            SavedScriptRecord? existing = Find(id);
            if (existing is not null && !string.Equals(existing.Level, level, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{id} is saved for {existing.Level}, so it can't be saved for {level}, not even with --replace. Use another id for {level}.");
            }

            if (existing is not null && !request.Replace)
            {
                throw new InvalidOperationException($"{id} is already saved, by the {existing.Lane} lane on {existing.SavedAt:u}. Pass --replace to replace it; bam desk run then tells the owner it was replaced.");
            }

            DateTimeOffset now = Clock.GetUtcNow();
            SavedScriptRecord record = new SavedScriptRecord(id, request.Title.Trim(), lane, $"{User}@{Machine}", now, Sha256(bytes), bytes.Length, shell, host, request.NeedsAdmin, level)
            {
                ReplacedAt = existing is null ? null : now,
                ReplacedSha256 = existing?.Sha256,
            };
            Directory.CreateDirectory(Root);
            WriteWhole(ScriptPath(id), bytes);
            WriteWhole(RecordPath(id), JsonSerializer.SerializeToUtf8Bytes(record, Indented));
            return record;
        }

        /// <summary>Reads a record, or null when the id isn't saved.</summary>
        /// <param name="id">The id.</param>
        /// <returns>The record, or null.</returns>
        public SavedScriptRecord? Find(string id)
        {
            string path = RecordPath(DeskIds.Require(id, "The id"));
            return File.Exists(path) ? DeskJson.Read<SavedScriptRecord>(File.ReadAllText(path)) : null;
        }

        /// <summary>
        /// Opens a saved script for running: reads its bytes once and checks them against the record's SHA-256. The bytes
        /// returned are the ones checked, and the only ones that may run.
        /// </summary>
        /// <param name="id">The id.</param>
        /// <returns>The record and the checked bytes.</returns>
        /// <exception cref="InvalidOperationException">The id isn't saved, the file is missing, or it doesn't match its SHA-256.</exception>
        public CheckedScript Open(string id)
        {
            string checkedId = DeskIds.Require(id, "The id");
            SavedScriptRecord record = Find(checkedId) ?? throw new InvalidOperationException($"No script is saved here under {checkedId}. Nothing ran. Ask the assistant, and check the id on the card.");
            string path = ScriptPath(checkedId);
            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"{checkedId}'s file is missing. Nothing ran. Ask the assistant to have it saved again.");
            }

            byte[] bytes = File.ReadAllBytes(path);
            if (!string.Equals(Sha256(bytes), record.Sha256, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{checkedId} changed since it was saved: its SHA-256 doesn't match its record. Nothing ran. Ask the assistant.");
            }

            return new CheckedScript(record, bytes);
        }

        /// <summary>Notes a run in the record, so <c>run</c> can say whether a script has run before.</summary>
        /// <param name="record">The record that ran.</param>
        /// <param name="exitCode">How it ended.</param>
        /// <returns>The updated record.</returns>
        public SavedScriptRecord NoteRun(SavedScriptRecord record, int exitCode)
        {
            ArgumentNullException.ThrowIfNull(record);
            SavedScriptRecord updated = record with { Runs = record.Runs + 1, LastRunAt = Clock.GetUtcNow(), LastExitCode = exitCode };
            WriteWhole(RecordPath(record.Id), JsonSerializer.SerializeToUtf8Bytes(updated, Indented));
            return updated;
        }

        /// <summary>Every saved record, by id.</summary>
        /// <returns>The records.</returns>
        public IReadOnlyList<SavedScriptRecord> List()
        {
            if (!Directory.Exists(Root))
            {
                return Array.Empty<SavedScriptRecord>();
            }

            return Directory.GetFiles(Root, "*" + RecordSuffix)
                .Select(path => DeskJson.Read<SavedScriptRecord>(File.ReadAllText(path)))
                .Where(record => record is not null && DeskIds.IsValid(record.Id))
                .Select(record => record!)
                .OrderBy(record => record.Id, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The SHA-256 of bytes, 64 lower-case hex digits.</summary>
        /// <param name="bytes">The bytes.</param>
        /// <returns>The hash.</returns>
        public static string Sha256(byte[] bytes)
        {
            return Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        /// <summary>Whether a host value names the owner's PC itself rather than a host reached over SSH.</summary>
        /// <param name="host">The host.</param>
        /// <returns>True for <c>local</c>.</returns>
        public static bool IsLocal(string host)
        {
            return string.Equals(host, LocalHost, StringComparison.OrdinalIgnoreCase);
        }

        private static string Shell(string? shell)
        {
            string chosen = shell?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!Shells.Contains(chosen, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Name the --shell: {string.Join(", ", Shells)} (\"{DeskLevel.Printable(chosen)}\" isn't one).");
            }

            return chosen;
        }

        // A host is "local", or an ssh destination: [user@]name, never starting with '-', so it can't be read as an option.
        private static string Host(string? host)
        {
            string chosen = host?.Trim() ?? string.Empty;
            bool valid = chosen.Length > 0 && chosen.Length <= 253 && chosen[0] != '-'
                && chosen.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '_' || c == '-' || c == '@')
                && chosen.Count(c => c == '@') <= 1 && !chosen.StartsWith('@') && !chosen.EndsWith('@');
            if (!valid)
            {
                throw new ArgumentException($"Name the --host: local for the owner's PC, or an ssh host such as bryan@192.168.4.44 (\"{DeskLevel.Printable(chosen)}\" isn't one).");
            }

            return IsLocal(chosen) ? LocalHost : chosen;
        }

        private string ScriptPath(string id) => Path.Combine(Root, id + ScriptSuffix);

        private string RecordPath(string id) => Path.Combine(Root, id + RecordSuffix);

        // Writes a file whole, through a temporary one beside it, readable only by this user on Unix.
        private static void WriteWhole(string path, byte[] bytes)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (FileStream stream = new FileStream(temporary, options))
            {
                stream.Write(bytes);
            }

            File.Move(temporary, path, true);
        }
    }

    /// <summary>What <c>bam desk script save</c> was asked to save.</summary>
    /// <param name="Id">The card's id, or a guide step's (<see cref="SavedScripts.StepId"/>).</param>
    /// <param name="Title">The title the owner sees.</param>
    /// <param name="Lane">The lane saving it.</param>
    /// <param name="Level">The level the card is on.</param>
    /// <param name="Shell">The shell it runs in.</param>
    /// <param name="Host"><c>local</c>, or the ssh host it runs on.</param>
    /// <param name="NeedsAdmin">Whether it runs as an administrator (sudo on another host).</param>
    /// <param name="Replace">Whether to replace a script saved under the id.</param>
    public sealed record ScriptSaveRequest(string Id, string Title, string Lane, string Level, string Shell, string Host, bool NeedsAdmin, bool Replace);

    /// <summary>A saved script's record. None of it comes from the desk.</summary>
    /// <param name="Id">The id.</param>
    /// <param name="Title">The title.</param>
    /// <param name="Lane">The lane that saved it.</param>
    /// <param name="SavedBy">Who saved it: user@machine.</param>
    /// <param name="SavedAt">When.</param>
    /// <param name="Sha256">The SHA-256 of its bytes.</param>
    /// <param name="Bytes">Its length.</param>
    /// <param name="Shell">The shell it runs in.</param>
    /// <param name="Host"><c>local</c>, or the ssh host.</param>
    /// <param name="NeedsAdmin">Whether it runs as an administrator.</param>
    /// <param name="Level">The level its card is on.</param>
    public sealed record SavedScriptRecord(string Id, string Title, string Lane, string SavedBy, DateTimeOffset SavedAt, string Sha256, long Bytes, string Shell, string Host, bool NeedsAdmin, string Level)
    {
        /// <summary>When it replaced an earlier script under the same id, if it did.</summary>
        public DateTimeOffset? ReplacedAt { get; init; }

        /// <summary>The SHA-256 of the script it replaced.</summary>
        public string? ReplacedSha256 { get; init; }

        /// <summary>How many times it has run.</summary>
        public int Runs { get; init; }

        /// <summary>When it last ran.</summary>
        public DateTimeOffset? LastRunAt { get; init; }

        /// <summary>How it last ended.</summary>
        public int? LastExitCode { get; init; }
    }

    /// <summary>A saved script whose bytes matched their record: these bytes, and no others, run.</summary>
    /// <param name="Record">The record.</param>
    /// <param name="Bytes">The checked bytes.</param>
    public sealed record CheckedScript(SavedScriptRecord Record, byte[] Bytes);
}
