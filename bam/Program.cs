using System.Reflection;
using Bam.Command;
using Bam.Console;
using Bam.DependencyInjection;
using Bam.Services;
using Bam.Shell;

namespace Bam
{
    [Serializable]
    class Program
    {
        static void Main(string[] args)
        {
            // The card command "bam desk run <id>" names its id without an option (bamtk#450).
            args = Bam.Desk.DeskMenuContainer.NormalizeRun(args);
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
            return new CommandHelp(menus, tools.LoadContexts().Keys);
        }
    }
}
