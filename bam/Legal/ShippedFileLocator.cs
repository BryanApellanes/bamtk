namespace Bam.Legal
{
    /// <summary>
    /// Finds a file shipped with the running tool. It looks beside the tool's assemblies first (a build copies LICENSE to
    /// its output), then at the package root when the assemblies sit in a NuGet tool package's <c>tools/&lt;tfm&gt;/&lt;rid&gt;</c>
    /// folder. A global tool (<c>~/.dotnet/tools/.store/bam-toolkit/&lt;version&gt;/bam-toolkit/&lt;version&gt;/tools/net10.0/any</c>),
    /// a local tool (<c>~/.nuget/packages/bam-toolkit/&lt;version&gt;/tools/net10.0/any</c>) and a <c>--tool-path</c>
    /// install all use that layout, with the package's files at the root three folders up.
    /// </summary>
    public sealed class ShippedFileLocator : IShippedFileLocator
    {
        private const string ToolsFolderName = "tools";

        /// <summary>
        /// Makes a locator for the running tool, starting at <see cref="AppContext.BaseDirectory"/>.
        /// </summary>
        public ShippedFileLocator() : this(AppContext.BaseDirectory)
        {
        }

        /// <summary>
        /// Makes a locator that starts at the given folder, the tool's assembly folder.
        /// </summary>
        /// <param name="baseDirectory">The folder the tool's assemblies are in.</param>
        public ShippedFileLocator(string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
            {
                throw new ArgumentException("Name the tool's folder.", nameof(baseDirectory));
            }

            DirectoryInfo assemblyFolder = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)));
            List<string> folders = new List<string> { assemblyFolder.FullName };
            DirectoryInfo? packageRoot = FindPackageRoot(assemblyFolder);
            if (packageRoot != null)
            {
                folders.Add(packageRoot.FullName);
            }

            this.Folders = folders;
        }

        /// <inheritdoc />
        public IReadOnlyList<string> Folders { get; }

        /// <inheritdoc />
        public string? Find(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
            {
                throw new ArgumentException($"'{fileName}' isn't a file name.", nameof(fileName));
            }

            foreach (string folder in Folders)
            {
                string path = Path.Combine(folder, fileName);
                if (File.Exists(path))
                {
                    return path;
                }
            }

            return null;
        }

        /// <summary>
        /// Gets the package root when the folder is a tool package's <c>tools/&lt;tfm&gt;/&lt;rid&gt;</c>, else null.
        /// </summary>
        private static DirectoryInfo? FindPackageRoot(DirectoryInfo assemblyFolder)
        {
            DirectoryInfo? tools = assemblyFolder.Parent?.Parent;
            if (tools == null || tools.Parent == null || !string.Equals(tools.Name, ToolsFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return tools.Parent;
        }
    }
}
