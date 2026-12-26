using Bam.Catalog;
using Bam.Console;
using Bam.DependencyInjection;
using Bam.Protocol.Client.Oauth;

namespace Bam.Catalog.Cli
{
    /// <summary>
    /// The <c>catalog</c> menu: commands over the catalog of what we offer (bam.catalog, threeheadz-tracker#94). Each
    /// command delegates to a class that carries its behavior; a failure throws, and the CLI reports its message and exits
    /// non-zero.
    /// </summary>
    [ConsoleMenu("catalog", Description = "Check the catalog of what we offer: applications, products, SKUs, bundles and domains")]
    public class CatalogMenuContainer : ConsoleMenuContainer
    {
        /// <summary>Makes the menu.</summary>
        /// <param name="serviceRegistry">The registry.</param>
        public CatalogMenuContainer(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        /// <inheritdoc />
        public override ServiceRegistry Configure(ServiceRegistry serviceRegistry)
        {
            return serviceRegistry;
        }

        /// <summary>
        /// <c>bam catalog check --file=catalog/catalog.json</c>: prints whether the catalog is sound, and every problem when
        /// it isn't. Exits non-zero when there's any problem, including a file that's missing or can't be read.
        /// </summary>
        /// <param name="file">The catalog file.</param>
        [ConsoleCommand("check", "Check a catalog file and list its problems: --file=<path to catalog.json>")]
        public void Check(string file)
        {
            IReadOnlyList<string> problems = new CatalogCheckCommand(new CatalogRules(), System.Console.Out).Check(file);
            if (problems.Count > 0)
            {
                throw new CatalogCheckFailedException($"The catalog check failed: {CatalogCheckCommand.Count(problems.Count, "problem")} in {ServerText.Printable(Path.GetFullPath(file))}.");
            }
        }
    }
}
