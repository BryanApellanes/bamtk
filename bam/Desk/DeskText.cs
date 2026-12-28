using System.Globalization;
using System.Text;
using Bam.Protocol.Client.Oauth;

namespace Bam.Desk
{
    /// <summary>
    /// How <c>bam desk</c> shows text it didn't write: desk text with control characters and direction marks removed, a
    /// saved script with them shown as text, and the list of what a note or answer can't start.
    /// </summary>
    public static class DeskText
    {
        /// <summary>
        /// What a note, or an answer read from the desk, can't start by itself (owner desk design, "What a note can start").
        /// <c>inbox</c> and <c>answers</c> print it with every note and answer.
        /// </summary>
        public static readonly IReadOnlyList<string> CannotStart = new[]
        {
            "running commands on the owner's machine beyond work already allowed without asking",
            "changing permissions, skills or standing rules",
            "waiving a review finding, or merging outside the review gate",
            "a production go: the owner gives gos in the session's own tab, never on the desk",
            "using or sharing credentials",
            "messages to other people",
            "purchases",
            "deletions",
        };

        /// <summary>The lines printed with each note and answer.</summary>
        /// <param name="indent">The indent before each line.</param>
        /// <returns>The lines.</returns>
        public static IEnumerable<string> CannotStartLines(string indent)
        {
            yield return indent + "It can't start these without the owner's word in the session's own tab:";
            foreach (string item in CannotStart)
            {
                yield return indent + "  - " + item;
            }
        }

        /// <summary>
        /// Desk text, one line: control characters, direction marks and zero-width characters removed
        /// (<see cref="ServerText.IsPrintable"/>), never cut.
        /// </summary>
        /// <param name="text">The text.</param>
        /// <returns>The printable text; empty for null.</returns>
        public static string Line(string? text)
        {
            return string.IsNullOrEmpty(text) ? string.Empty : new string(text.Where(ServerText.IsPrintable).ToArray());
        }

        /// <summary>Desk text that may run over several lines, each made printable by <see cref="Line"/> and indented.</summary>
        /// <param name="text">The text.</param>
        /// <param name="indent">The indent.</param>
        /// <returns>The lines.</returns>
        public static IEnumerable<string> Lines(string? text, string indent)
        {
            if (string.IsNullOrEmpty(text))
            {
                yield break;
            }

            foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                yield return indent + Line(line);
            }
        }

        /// <summary>
        /// A saved script as <c>run</c> shows it: every character that isn't printable (escape sequences, direction marks,
        /// zero-width characters, a lone carriage return, a NUL) is written as text, such as <c>&lt;U+001B&gt;</c>, so what
        /// the owner reads is what runs. Line breaks and tabs stay. Each line is numbered.
        /// </summary>
        /// <param name="script">The script's text, decoded from the checked bytes.</param>
        /// <returns>The numbered lines.</returns>
        public static IReadOnlyList<string> Visible(string script)
        {
            ArgumentNullException.ThrowIfNull(script);
            List<string> lines = new List<string>();
            StringBuilder line = new StringBuilder();
            for (int index = 0; index < script.Length; index++)
            {
                char c = script[index];
                if (c == '\n')
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }
                else if (c == '\r' && index + 1 < script.Length && script[index + 1] == '\n')
                {
                    // A Windows line ending is a line break.
                }
                else if (c == '\t' || ServerText.IsPrintable(c))
                {
                    line.Append(c);
                }
                else
                {
                    line.Append("<U+").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture)).Append('>');
                }
            }

            if (line.Length > 0)
            {
                lines.Add(line.ToString());
            }

            int width = lines.Count.ToString(CultureInfo.InvariantCulture).Length;
            return lines.Select((text, number) => (number + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width) + " | " + text).ToList();
        }
    }

    /// <summary>
    /// The rule for desk ids and lane names, as bam.sites' <c>AssistantIds</c> has it: 1 to 64 of A-Z, a-z, 0-9, '.', '_'
    /// and '-', not only dots. <c>bam desk</c> also refuses one that starts with '-', so an id can never read as an option.
    /// </summary>
    public static class DeskIds
    {
        /// <summary>The longest id.</summary>
        public const int MaxLength = 64;

        /// <summary>Whether a value is an id <c>bam desk</c> accepts.</summary>
        /// <param name="value">The value.</param>
        /// <returns>True when it's 1 to 64 route-safe characters, not only dots, not starting with '-'.</returns>
        public static bool IsValid(string? value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > MaxLength || value.Trim('.').Length == 0 || value[0] == '-')
            {
                return false;
            }

            return value.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '_' || c == '-');
        }

        /// <summary>Checks an id.</summary>
        /// <param name="value">The value.</param>
        /// <param name="what">What it names, for the message, such as <c>--id</c>.</param>
        /// <returns>The id.</returns>
        /// <exception cref="ArgumentException">It isn't valid.</exception>
        public static string Require(string? value, string what)
        {
            if (!IsValid(value))
            {
                throw new ArgumentException($"{what} \"{DeskLevel.Printable(value ?? string.Empty)}\" isn't an id: an id is 1 to 64 of A-Z, a-z, 0-9, '.', '_' and '-', not only dots, and doesn't start with '-'.");
            }

            return value!;
        }
    }
}
