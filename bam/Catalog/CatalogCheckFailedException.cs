namespace Bam.Catalog.Cli
{
    /// <summary>
    /// Thrown by <c>bam catalog check</c> after it has printed a catalog's problems, so the CLI exits non-zero with a
    /// one-line summary rather than the list a second time.
    /// </summary>
    public sealed class CatalogCheckFailedException : Exception
    {
        /// <summary>Makes the exception.</summary>
        /// <param name="message">The summary.</param>
        public CatalogCheckFailedException(string message) : base(message)
        {
        }
    }
}
