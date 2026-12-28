using System.Reflection;
using Bam.Command;
using Bam.Console;
using Bam.DependencyInjection;
using Bam.Legal;
using Bam.Services;
using Bam.Shell;

namespace Bam
{
    [Serializable]
    class Program
    {
        static void Main(string[] args)
        {
            int? legal = RunLegalNotices(args);
            if (legal.HasValue)
            {
                BamConsoleContext.Exit(legal.Value);
                return;
            }

            Configure();
            HelpAnswer? help = CreateHelp().Answer(args);
            if (help != null)
            {
                if (help.ExitCode == 0)
                {
                    System.Console.Write(help.Text);
                }
                else
                {
                    System.Console.Error.Write(help.Text);
                }
                BamConsoleContext.Exit(help.ExitCode);
                return;
            }

            BamCommandContext.Main(args);
        }

        /// <summary>
        /// The <c>license</c> command, as the help listing shows it.
        /// </summary>
        internal static readonly BuiltInCommand License = new BuiltInCommand(
            LegalNotices.LicenseCommand,
            "Print the license; --third-party prints the third-party notices",
            LegalNotices.Usage);

        /// <summary>
        /// Answers <c>bam --version</c> and <c>bam license [--third-party]</c> before anything else loads (bamtk#580).
        /// </summary>
        /// <returns>The exit code, or null for any other command.</returns>
        static int? RunLegalNotices(string[] args)
        {
            // Not disposed: the process's standard output stays open for the rest of the run. Files are copied to the raw
            // stream unchanged; text goes through Console.Out so it is encoded the way the console expects.
            Stream output = System.Console.OpenStandardOutput();
            LegalNotices notices = new LegalNotices(LegalNotices.GetToolVersion(), new ShippedFileLocator(), output, System.Console.Out, System.Console.Error);
            return notices.Run(args);
        }

        static void Configure()
        {
            ServiceRegistry serviceRegistry = new ServiceRegistry();
            serviceRegistry.CombineWith(BamConsoleContext.Current.ServiceRegistry);
            serviceRegistry.CombineWith(BamCommandContext.Current.ServiceRegistry);

            serviceRegistry
                .For<ICommandArgumentParser>().Use<CommandArgumentParser>()
                .For<IBrokeredCommandArgumentProvider>().Use<SerializedFileBrokeredCommandArgumentProvider>()
                .For<ICommandBroker>().Use<CompositeCommandBroker>();

            BamCommandContext.Current.ServiceRegistry.CombineWith(serviceRegistry);
        }

        /// <summary>
        /// Builds the help listing from the same sources the broker uses: the menus in this assembly (plus any in
        /// <see cref="MenuSpecs.LoadList"/>) and the tools in the toolkit directory. The menus are created separately
        /// so the broker's own menu manager isn't loaded twice.
        /// </summary>
        static CommandHelp CreateHelp()
        {
            ServiceRegistry registry = BamCommandContext.Current.ServiceRegistry;
            IMenuProvider menuProvider = registry.Get<IMenuProvider>();
            IEnumerable<MenuSpecs> specs = MenuSpecs.LoadList.Concat(MenuSpecs.Scan(Assembly.GetExecutingAssembly()));
            List<IMenu> menus = specs.SelectMany(spec => spec.CreateMenus(menuProvider)).ToList();
            ProcessCommandContextResolver tools = new ProcessCommandContextResolver(registry.Get<ProcessCommandRunner>());
            return new CommandHelp(menus, tools.LoadContexts().Keys, new BuiltInCommand[] { License });
        }
    }
}
