namespace Bam.Desk
{
    /// <summary>
    /// The levels the owner desk runs at: <c>dev</c>, <c>test</c> and <c>production</c>. Each level has its own lanes file
    /// on its server, and its own keys on a lane's machine, so a key made for dev can never sign for production.
    /// </summary>
    public static class DeskLevel
    {
        /// <summary>The dev level.</summary>
        public const string Dev = "dev";

        /// <summary>The test level.</summary>
        public const string Test = "test";

        /// <summary>The production level.</summary>
        public const string Production = "production";

        /// <summary>The three levels, in the order they're deployed.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Dev, Test, Production };

        /// <summary>
        /// Reads a <c>--level</c> value. It must be one of <see cref="All"/>, spelled out and in lower case, so a level
        /// in a handle or a lanes file is always written the same way.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The level.</returns>
        /// <exception cref="ArgumentException">The value isn't one of the three levels.</exception>
        public static string Parse(string? value)
        {
            string level = value?.Trim() ?? string.Empty;
            if (!All.Contains(level, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Name the level: --level=dev, --level=test or --level=production (\"{Printable(level)}\" isn't one).");
            }

            return level;
        }

        internal static string Printable(string text)
        {
            return new string(text.Select(character => char.IsControl(character) ? '?' : character).Take(80).ToArray());
        }
    }
}
