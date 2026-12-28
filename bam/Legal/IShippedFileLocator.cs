namespace Bam.Legal
{
    /// <summary>
    /// Finds a file shipped with the running tool, such as its LICENSE.
    /// </summary>
    public interface IShippedFileLocator
    {
        /// <summary>Gets the folders searched, in the order they're searched.</summary>
        IReadOnlyList<string> Folders { get; }

        /// <summary>
        /// Finds a shipped file by name.
        /// </summary>
        /// <param name="fileName">The file's name, for example <c>LICENSE</c>.</param>
        /// <returns>The file's full path, or null when no searched folder has it.</returns>
        string? Find(string fileName);
    }
}
