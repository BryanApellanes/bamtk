using System.Reflection;
using System.Text;
using Bam.Console;
using Bam.Shell;

namespace Bam
{
    /// <summary>
    /// Lists what <c>bam</c> can run: each menu (for example <c>generate</c>) with its commands, and the external tools
    /// found in the toolkit directory. Answers <c>bam</c>, <c>bam --help</c>, <c>bam help &lt;command&gt;</c>,
    /// <c>bam &lt;command&gt;</c>, <c>bam &lt;command&gt; --help</c> and <c>bam &lt;command&gt; &lt;subcommand&gt; --help</c>; every other
    /// invocation is left to the command broker.
    /// </summary>
    public sealed class CommandHelp
    {
        private static readonly string[] HelpFlags = new string[] { "--help", "-h", "-?", "/?", "help" };

        /// <summary>
        /// Initializes the listing from the menus bam loads and the names of the tools it can run.
        /// </summary>
        /// <param name="menus">The menus, as the command broker loads them.</param>
        /// <param name="toolNames">The names of external tools the broker can run.</param>
        /// <param name="builtIns">The commands bam answers itself, before the broker, such as <c>license</c>.</param>
        public CommandHelp(IEnumerable<IMenu> menus, IEnumerable<string> toolNames, IEnumerable<BuiltInCommand>? builtIns = null)
        {
            this.BuiltIns = (builtIns ?? Enumerable.Empty<BuiltInCommand>())
                .Where(command => command != null && !string.IsNullOrWhiteSpace(command.Name))
                .GroupBy(command => command.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToList();

            this.Menus = menus
                .Where(menu => menu != null)
                .GroupBy(menu => menu.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(menu => menu.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            List<string> tools = toolNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // The broker resolves menus first, so a tool with a menu's name can't run (bamtk#300); bam answers a built-in
            // such as license before the broker, so a tool with a built-in's name can't run either.
            this.HiddenToolNames = tools.Where(IsHiddenTool).ToList();
            this.ToolNames = tools.Where(name => !IsHiddenTool(name)).ToList();
        }

        /// <summary>Gets the menus, one per name, in name order.</summary>
        public IReadOnlyList<IMenu> Menus { get; }

        /// <summary>Gets the commands bam answers itself, before the broker.</summary>
        public IReadOnlyList<BuiltInCommand> BuiltIns { get; }

        /// <summary>Gets the names of the external tools bam can run, in name order.</summary>
        public IReadOnlyList<string> ToolNames { get; }

        /// <summary>
        /// Gets the names of external tools that a menu or built-in command of the same name hides, in name order. bam
        /// runs the command, never the tool.
        /// </summary>
        public IReadOnlyList<string> HiddenToolNames { get; }

        /// <summary>
        /// Gets whether an argument asks for help: <c>--help</c>, <c>-h</c>, <c>-?</c>, <c>/?</c> or <c>help</c>, in any case.
        /// </summary>
        /// <param name="argument">The argument.</param>
        /// <returns>True for a help flag.</returns>
        public static bool IsHelpFlag(string? argument)
        {
            return argument != null && HelpFlags.Contains(argument, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gets whether an argument is a help option (<c>--help</c>, <c>-h</c>, <c>-?</c> or <c>/?</c>); unlike
        /// <see cref="IsHelpFlag"/>, the bare word <c>help</c> doesn't count.
        /// </summary>
        /// <param name="argument">The argument.</param>
        /// <returns>True for a help option.</returns>
        public static bool IsHelpOption(string? argument)
        {
            return IsHelpFlag(argument) && !string.Equals(argument, "help", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Answers the arguments if they ask for help or name no command, else returns null so the broker runs them.
        /// </summary>
        /// <param name="arguments">The command-line arguments.</param>
        /// <returns>The help to print, or null when the arguments are a command for the broker.</returns>
        public HelpAnswer? Answer(string[]? arguments)
        {
            string[] args = arguments ?? new string[] { };
            if (args.Length == 0)
            {
                return new HelpAnswer(Render(), 0);
            }

            if (IsHelpFlag(args[0]))
            {
                if (args.Length > 1 && !IsHelpFlag(args[1]))
                {
                    return AnswerFor(args[1]);
                }
                return new HelpAnswer(Render(), 0);
            }

            IMenu? menu = FindMenu(args[0]);
            if (menu != null)
            {
                // The broker has no help of its own, so "bam <menu> <subcommand> --help" lists the menu too. Only the
                // option forms count after the subcommand: a bare "help" there could be a value.
                if (args.Length == 1 || IsHelpFlag(args[1]) || args.Skip(2).Any(IsHelpOption))
                {
                    return new HelpAnswer(Render(menu), 0);
                }
                return null;
            }

            if (IsTool(args[0]))
            {
                // A tool prints its own help and runs with no arguments.
                return null;
            }

            if (args.Length == 1 || IsHelpFlag(args[1]))
            {
                return AnswerFor(args[0]);
            }

            return null;
        }

        /// <summary>
        /// Renders every menu with its commands, then the external tools.
        /// </summary>
        /// <returns>The full listing.</returns>
        public string Render()
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("bam: the Bam toolkit command line.");
            text.AppendLine();
            text.AppendLine("Usage:");
            text.AppendLine("  bam <command> <subcommand> [options]");
            text.AppendLine("  bam <command> --help");
            text.AppendLine("  bam --version");
            text.AppendLine();
            text.AppendLine("Commands:");
            if (Menus.Count == 0 && BuiltIns.Count == 0)
            {
                text.AppendLine("  (none)");
            }

            // Menus and built-in commands are listed together, in name order.
            List<string> names = Menus.Select(menu => menu.Name)
                .Concat(BuiltIns.Select(command => command.Name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (string name in names)
            {
                BuiltInCommand? builtIn = FindBuiltIn(name);
                if (builtIn != null)
                {
                    text.AppendLine(Line("  ", builtIn.Name, builtIn.Description));
                    continue;
                }

                AppendMenu(text, Menus.First(menu => string.Equals(menu.Name, name, StringComparison.Ordinal)));
            }

            if (ToolNames.Count > 0 || HiddenToolNames.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("Tools:");
                foreach (string toolName in ToolNames)
                {
                    text.AppendLine("  " + toolName);
                }

                foreach (string toolName in HiddenToolNames)
                {
                    text.AppendLine(string.Format("  {0} (not run: the '{0}' command has the same name)", toolName));
                }
            }

            return text.ToString();
        }

        /// <summary>
        /// Renders one menu with its commands.
        /// </summary>
        /// <param name="menu">The menu.</param>
        /// <returns>The menu's listing.</returns>
        public string Render(IMenu menu)
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine(string.Format("Usage: bam {0} <subcommand> [options]", menu.Name));
            text.AppendLine();
            AppendMenu(text, menu);
            return text.ToString();
        }

        /// <summary>
        /// Finds a menu by any name the broker resolves it by: its name, display name or container type name.
        /// </summary>
        /// <param name="name">The name, matched case-sensitively as the broker matches it.</param>
        /// <returns>The menu, or null.</returns>
        public IMenu? FindMenu(string name)
        {
            return Menus.FirstOrDefault(menu =>
                string.Equals(menu.Name, name, StringComparison.Ordinal)
                || string.Equals(menu.DisplayName, name, StringComparison.Ordinal)
                || string.Equals(menu.ContainerType?.Name, name, StringComparison.Ordinal));
        }

        /// <summary>
        /// Gets the name a command is typed as: its <see cref="ConsoleCommandAttribute"/> option name, else its display name.
        /// </summary>
        /// <param name="item">The menu item.</param>
        /// <returns>The command name.</returns>
        public static string GetCommandName(IMenuItem item)
        {
            if (item.Attribute is ConsoleCommandAttribute command && !string.IsNullOrEmpty(command.OptionName))
            {
                return command.OptionName;
            }
            return item.DisplayName;
        }

        /// <summary>
        /// Finds a built-in command by name.
        /// </summary>
        /// <param name="name">The name, matched case-sensitively.</param>
        /// <returns>The command, or null.</returns>
        public BuiltInCommand? FindBuiltIn(string name)
        {
            return BuiltIns.FirstOrDefault(command => string.Equals(command.Name, name, StringComparison.Ordinal));
        }

        private bool IsHiddenTool(string name)
        {
            return FindMenu(name) != null || FindBuiltIn(name) != null;
        }

        private bool IsTool(string name)
        {
            return ToolNames.Contains(name, StringComparer.Ordinal);
        }

        private HelpAnswer AnswerFor(string name)
        {
            BuiltInCommand? builtIn = FindBuiltIn(name);
            if (builtIn != null)
            {
                return new HelpAnswer(builtIn.Usage, 0);
            }

            IMenu? menu = FindMenu(name);
            if (menu != null)
            {
                return new HelpAnswer(Render(menu), 0);
            }

            if (IsTool(name))
            {
                return new HelpAnswer(string.Format("'{0}' is an external tool; run 'bam {0} --help' for its own help.{1}", name, Environment.NewLine), 0);
            }

            return new HelpAnswer(string.Format("Unknown command '{0}'.{1}{1}{2}", name, Environment.NewLine, Render()), 1);
        }

        private static void AppendMenu(StringBuilder text, IMenu menu)
        {
            string? description = menu.ContainerType?.GetCustomAttribute<MenuAttribute>(true)?.Description;
            text.AppendLine(Line("  ", menu.Name, description));
            foreach (IMenuItem item in menu.Items.OrderBy(GetCommandName, StringComparer.OrdinalIgnoreCase))
            {
                text.AppendLine(Line("      ", GetCommandName(item), GetDescription(item)));
            }
        }

        private static string? GetDescription(IMenuItem item)
        {
            if (item.Attribute is ConsoleCommandAttribute command)
            {
                return command.Description;
            }
            if (item.Attribute is MenuItemAttribute menuItem)
            {
                return menuItem.Description;
            }
            return null;
        }

        private static string Line(string indent, string name, string? description)
        {
            if (string.IsNullOrWhiteSpace(description))
            {
                return indent + name;
            }
            return string.Format("{0}{1,-24} {2}", indent, name, description);
        }
    }
}
