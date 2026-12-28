namespace Bam.Legal
{
    /// <summary>
    /// The names of the legal files the bam-toolkit package ships at its root, which <c>bam license</c> prints (bamtk#580).
    /// </summary>
    public static class LegalNoticeFiles
    {
        /// <summary>The license, packed at the package root since bamtk#571.</summary>
        public const string License = "LICENSE";

        /// <summary>
        /// The third-party notices, packed at the package root beside LICENSE by bamtk#581 (for bamtk#573). A package
        /// without it makes <c>bam license --third-party</c> report the file missing.
        /// </summary>
        public const string ThirdPartyNotices = "THIRD-PARTY-NOTICES.txt";
    }
}
