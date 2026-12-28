namespace Bam.Desk
{
    /// <summary>
    /// Reads the values <c>bam desk</c>'s options carry: lists, links and a question's options, written so they fit one
    /// shell argument each.
    /// </summary>
    public static class DeskArguments
    {
        /// <summary>The Status page's sections.</summary>
        public static readonly IReadOnlyList<string> Sections = new[] { "you", "progress", "queue", "ready", "done" };

        /// <summary>The question tiers.</summary>
        public static readonly IReadOnlyList<string> Tiers = new[] { "P0", "P1", "P2", "P3", "P4" };

        /// <summary>A list split at <paramref name="separator"/>, each item trimmed, empty ones dropped.</summary>
        /// <param name="value">The value.</param>
        /// <param name="separator">The separator.</param>
        /// <returns>The items.</returns>
        public static IReadOnlyList<string> List(string? value, char separator)
        {
            return string.IsNullOrWhiteSpace(value)
                ? Array.Empty<string>()
                : value.Split(separator).Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
        }

        /// <summary>Lane names, comma-separated, each checked.</summary>
        /// <param name="value">The value, such as <c>web,release-ops</c>.</param>
        /// <param name="option">The option, for the message.</param>
        /// <returns>The lanes.</returns>
        public static IReadOnlyList<string> Lanes(string? value, string option)
        {
            return List(value, ',').Select(lane => DeskIds.Require(lane, option)).ToList();
        }

        /// <summary>Links: <c>text|https://...</c>, separated by <c>;</c>. Only absolute https links are accepted.</summary>
        /// <param name="value">The value.</param>
        /// <returns>The links.</returns>
        public static IReadOnlyList<DeskLinkData> Links(string? value)
        {
            List<DeskLinkData> links = new List<DeskLinkData>();
            foreach (string item in List(value, ';'))
            {
                int bar = item.LastIndexOf('|');
                string text = bar < 0 ? item : item.Substring(0, bar).Trim();
                string href = bar < 0 ? item : item.Substring(bar + 1).Trim();
                if (!Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
                {
                    throw new ArgumentException($"--links takes text|https://address pairs separated by ';' (\"{DeskLevel.Printable(item)}\" has no https address).");
                }

                links.Add(new DeskLinkData(text.Length == 0 ? href : text, href));
            }

            return links;
        }

        /// <summary>A question's options: <c>id=Label</c> separated by <c>;</c>, with <c>*</c> after the recommended one's label.</summary>
        /// <param name="value">The value, such as <c>a=Approve*;b=Wait</c>.</param>
        /// <returns>The options.</returns>
        public static IReadOnlyList<QuestionOptionData> Options(string? value)
        {
            List<QuestionOptionData> options = new List<QuestionOptionData>();
            foreach (string item in List(value, ';'))
            {
                int equals = item.IndexOf('=');
                string id = equals < 0 ? string.Empty : item.Substring(0, equals).Trim();
                string label = equals < 0 ? string.Empty : item.Substring(equals + 1).Trim();
                bool recommended = label.EndsWith('*');
                label = recommended ? label.Substring(0, label.Length - 1).Trim() : label;
                if (!DeskIds.IsValid(id) || label.Length == 0)
                {
                    throw new ArgumentException($"--options takes id=Label pairs separated by ';', with * after the recommended label (\"{DeskLevel.Printable(item)}\" isn't one).");
                }

                options.Add(new QuestionOptionData(id, label, recommended));
            }

            if (options.Count < 2)
            {
                throw new ArgumentException("A question needs at least two --options, such as --options=\"a=Approve*;b=Wait\".");
            }

            if (options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != options.Count)
            {
                throw new ArgumentException("Each of a question's --options needs its own id.");
            }

            return options;
        }

        /// <summary>A section of the Status page.</summary>
        /// <param name="value">The value.</param>
        /// <returns>The section, lower case.</returns>
        public static string Section(string? value)
        {
            string section = value?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!Sections.Contains(section, StringComparer.Ordinal))
            {
                throw new ArgumentException($"--section is one of {string.Join(", ", Sections)}.");
            }

            return section;
        }

        /// <summary>A question's tier, or a status item's, P0 to P4.</summary>
        /// <param name="value">The value.</param>
        /// <param name="required">Whether it must be given.</param>
        /// <returns>The tier, or null when not given and not required.</returns>
        public static string? Tier(string? value, bool required)
        {
            if (string.IsNullOrWhiteSpace(value) && !required)
            {
                return null;
            }

            string tier = value?.Trim().ToUpperInvariant() ?? string.Empty;
            if (!Tiers.Contains(tier, StringComparer.Ordinal))
            {
                throw new ArgumentException($"--tier is one of {string.Join(", ", Tiers)}.");
            }

            return tier;
        }

        /// <summary>A version: 0 to create, else the version last read.</summary>
        /// <param name="version">The value.</param>
        /// <returns>The version.</returns>
        public static long Version(long version)
        {
            if (version < 0)
            {
                throw new ArgumentException("--version is 0 to create a record, else the version you last read.");
            }

            return version;
        }
    }
}
