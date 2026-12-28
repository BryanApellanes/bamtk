using System.Text.Json;

namespace Bam.Desk
{
    /// <summary>
    /// Where <c>bam desk</c> keeps what it remembers on this machine, apart for each level: the desk's address for that
    /// level and the read cursors (<see cref="DeskCursorData"/>), under <c>~/.bam/desk/levels/&lt;level&gt;/</c>. A cursor
    /// is kept per key handle and per read (<c>answers</c>, <c>inbox</c>, <c>events</c>), so two lanes on one machine never
    /// share one.
    /// </summary>
    public sealed class DeskPlace
    {
        /// <summary>The environment variable that moves the folder from <c>~/.bam/desk</c>.</summary>
        public const string RootVariable = "BAM_DESK_HOME";

        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions(DeskJson.Options) { WriteIndented = true };

        /// <summary>Makes the place for one level.</summary>
        /// <param name="root">The folder that holds a folder for each level.</param>
        /// <param name="level">The level.</param>
        public DeskPlace(string root, string level)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            Level = DeskLevel.Parse(level);
            Folder = Path.Combine(Path.GetFullPath(root), "levels", Level);
        }

        /// <summary><see cref="RootVariable"/> when it's set, otherwise <c>~/.bam/desk</c>.</summary>
        public static string DefaultRoot
        {
            get
            {
                string? configured = Environment.GetEnvironmentVariable(RootVariable);
                return string.IsNullOrWhiteSpace(configured) ? Path.Combine(BamProfile.Path, "desk") : configured;
            }
        }

        /// <summary>The level.</summary>
        public string Level { get; }

        /// <summary>The level's folder.</summary>
        public string Folder { get; }

        /// <summary>The desk's address at a level when nothing else is configured.</summary>
        /// <param name="level">The level.</param>
        /// <returns>The address: <c>https://dev.assistant.threeheadz.com</c>, the <c>test.</c> one, or <c>https://assistant.threeheadz.com</c>.</returns>
        public static Uri DefaultHost(string level)
        {
            string checkedLevel = DeskLevel.Parse(level);
            return checkedLevel == DeskLevel.Production
                ? new Uri("https://assistant.threeheadz.com")
                : new Uri($"https://{checkedLevel}.assistant.threeheadz.com");
        }

        /// <summary>
        /// The desk's address: <paramref name="given"/> when given, else the level's <c>settings.json</c> <c>host</c>, else
        /// <see cref="DefaultHost"/>. It must be an https origin, so a signed request never goes out in the clear.
        /// </summary>
        /// <param name="given">The <c>--host</c> value, if any.</param>
        /// <returns>The address.</returns>
        /// <exception cref="ArgumentException">The address isn't an absolute https origin.</exception>
        public Uri Host(string? given)
        {
            string? configured = given;
            if (string.IsNullOrWhiteSpace(configured))
            {
                string settings = Path.Combine(Folder, "settings.json");
                configured = File.Exists(settings) ? DeskJson.Read<DeskLevelSettings>(File.ReadAllText(settings))?.Host : null;
            }

            if (string.IsNullOrWhiteSpace(configured))
            {
                return DefaultHost(Level);
            }

            if (!Uri.TryCreate(configured.Trim(), UriKind.Absolute, out Uri? host) || host.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(host.UserInfo) || (host.AbsolutePath != "/" && host.AbsolutePath.Length > 0) || host.Query.Length > 0)
            {
                throw new ArgumentException($"The desk's address \"{DeskLevel.Printable(configured)}\" must be an https origin, such as https://dev.assistant.threeheadz.com.");
            }

            return host;
        }

        /// <summary>Reads a cursor, or null when there is none yet.</summary>
        /// <param name="handle">The key's handle.</param>
        /// <param name="read">The read: <c>answers</c>, <c>inbox</c> or <c>events</c>.</param>
        /// <returns>The cursor, or null.</returns>
        public DeskCursorData? Cursor(string handle, string read)
        {
            string path = CursorPath(handle, read);
            return File.Exists(path) ? DeskJson.Read<DeskCursorData>(File.ReadAllText(path)) : null;
        }

        /// <summary>Keeps a cursor: the epoch and revision together, written whole, so a crash never leaves half of one.</summary>
        /// <param name="handle">The key's handle.</param>
        /// <param name="read">The read.</param>
        /// <param name="cursor">The cursor.</param>
        public void Keep(string handle, string read, DeskCursorData cursor)
        {
            ArgumentNullException.ThrowIfNull(cursor);
            Directory.CreateDirectory(Folder);
            string path = CursorPath(handle, read);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(cursor, Indented));
            File.Move(temporary, path, true);
        }

        private string CursorPath(string handle, string read)
        {
            DeskIds.Require(handle, "The handle");
            DeskIds.Require(read, "The read");
            return Path.Combine(Folder, $"{handle}.{read}.cursor.json");
        }
    }

    /// <summary>Where a "what's new since" read starts: the desk's epoch and the revision already read, kept together.</summary>
    /// <param name="Epoch">The epoch.</param>
    /// <param name="Revision">The revision.</param>
    public sealed record DeskCursorData(string Epoch, long Revision);

    /// <summary>A level's optional <c>settings.json</c>.</summary>
    /// <param name="Host">The desk's address at that level.</param>
    public sealed record DeskLevelSettings(string? Host);
}
