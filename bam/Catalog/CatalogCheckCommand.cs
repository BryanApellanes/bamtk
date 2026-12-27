using Bam.Catalog;
using Bam.Protocol.Client.Oauth;

namespace Bam.Catalog.Cli
{
    /// <summary>
    /// <c>bam catalog check</c>: reads a <c>catalog.json</c> the way a host does (<see cref="FileCatalogSource"/>) and says
    /// whether it's sound, printing every problem when it isn't (bamtk#517, story 4 of threeheadz-tracker#94). The menu
    /// command (<see cref="CatalogMenuContainer"/>) is a thin wrapper, so this class carries the behavior and the tests.
    /// </summary>
    public sealed class CatalogCheckCommand
    {
        private readonly CatalogRules _rules;
        private readonly TextWriter _output;

        /// <summary>Makes the command.</summary>
        /// <param name="rules">The rules to check with.</param>
        /// <param name="output">Where the result goes.</param>
        public CatalogCheckCommand(CatalogRules rules, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(rules);
            ArgumentNullException.ThrowIfNull(output);
            _rules = rules;
            _output = output;
        }

        /// <summary>
        /// Checks the file and prints the result: a one-line summary when it's sound, followed by a warning line for each
        /// value left to its default (<see cref="CatalogRules.Warnings"/>), else one line per problem. Warnings never count
        /// as problems. The file's
        /// text is printed only through <see cref="ServerText.Printable"/>, so a hostile file can't send terminal escapes.
        /// </summary>
        /// <param name="file">The catalog file.</param>
        /// <returns>The problems found; empty when the catalog is sound.</returns>
        public IReadOnlyList<string> Check(string? file)
        {
            if (string.IsNullOrWhiteSpace(file))
            {
                throw new ArgumentException("Name the catalog file: --file=catalog/catalog.json");
            }

            string path = Path.GetFullPath(file);
            CatalogDocument document;
            try
            {
                document = new FileCatalogSource(path, _rules).Load();
            }
            catch (CatalogException e)
            {
                _output.WriteLine($"{ServerText.Printable(path)} has {Count(e.Problems.Count, "problem")}:");
                foreach (string problem in e.Problems)
                {
                    _output.WriteLine($"- {ServerText.Printable(problem)}");
                }

                return e.Problems;
            }

            _output.WriteLine($"{ServerText.Printable(path)} is sound: {Count(document.Applications.Count, "application")}, {Count(document.Products.Count, "product")}, {Count(document.Skus.Count, "SKU")}, {Count(document.Bundles.Count, "bundle")} and {Count(document.Domains.Count, "domain")}.");
            foreach (CatalogFinding warning in _rules.Warnings(document))
            {
                _output.WriteLine($"Warning: {ServerText.Printable(warning.ToString())}");
            }

            return Array.Empty<string>();
        }

        /// <summary>A count with its noun, e.g. <c>1 bundle</c> or <c>3 domains</c>.</summary>
        /// <param name="count">How many.</param>
        /// <param name="noun">The noun, singular.</param>
        /// <returns>The phrase.</returns>
        internal static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
    }
}
