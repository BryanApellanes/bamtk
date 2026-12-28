using Bam.Console;
using Bam.DependencyInjection;
using Bam.Shell;
using Bam.Test;
using Bam.Tests.TestClasses;

namespace Bam.Tests.Unit
{
    [UnitTestMenu("CommandHelp should")]
    public class CommandHelpShould : UnitTestMenuContainer
    {
        public CommandHelpShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void ListEveryMenuCommandAndTool()
        {
            When.A<CommandHelp>("lists every menu, its commands with descriptions, and the tools",
                CreateHelp("db", "test"),
                (help) =>
                {
                    HelpAnswer? none = help.Answer(new string[] { });
                    HelpAnswer? flag = help.Answer(new string[] { "--help" });
                    HelpAnswer?[] doubled = new HelpAnswer?[]
                    {
                        help.Answer(new string[] { "--help", "--help" }),
                        help.Answer(new string[] { "help", "help" }),
                        help.Answer(new string[] { "help", "--help" }),
                        help.Answer(new string[] { "-h", "help" })
                    };
                    return new ListingOutcome(none, flag, doubled);
                })
            .TheTest
            .ShouldPass<ListingOutcome>((because, outcome) =>
            {
                because.ItsTrue("bam with no arguments answers with help", outcome.NoArguments != null);
                because.ItsTrue("--help answers with help", outcome.HelpFlag != null);
                string text = outcome.HelpFlag?.Text ?? string.Empty;
                because.ItsTrue("no arguments and --help print the same listing", outcome.NoArguments?.Text == text);
                because.ItsTrue("help exits 0", outcome.HelpFlag?.ExitCode == 0 && outcome.NoArguments?.ExitCode == 0);
                because.ItsTrue("the fixture menu is listed with its description", text.Contains("fixture") && text.Contains("Test fixture menu"));
                because.ItsTrue("the generate menu is listed", text.Contains("generate") && text.Contains("Generate service clients and decorators"));
                because.ItsTrue("a command is listed with its description", text.Contains("another") && text.Contains("Prints a line"));
                because.ItsTrue("a command with no description is listed", text.Contains("zeta"));
                because.ItsTrue("every generate command is listed", text.Contains("service-client-init") && text.Contains("decorator-init"));
                because.ItsTrue("the tools are listed", text.Contains("Tools:") && text.Contains("  db") && text.Contains("  test"));
                because.ItsTrue("a help flag after a help flag gives the full listing, exit 0", outcome.Doubled.All(answer => answer?.ExitCode == 0 && answer.Text == text));
                because.ItsTrue("commands are in name order", text.IndexOf("another", StringComparison.Ordinal) < text.IndexOf("zeta", StringComparison.Ordinal));
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void AnswerOneMenuForEveryWayOfAsking()
        {
            When.A<CommandHelp>("answers one menu for 'bam fixture', 'bam fixture --help', 'bam fixture -h' and 'bam help fixture'",
                CreateHelp(),
                (help) => new MenuOutcome(
                    help.Answer(new string[] { "fixture" }),
                    help.Answer(new string[] { "fixture", "--help" }),
                    help.Answer(new string[] { "fixture", "-H" }),
                    help.Answer(new string[] { "help", "fixture" }),
                    help.Answer(new string[] { "DispatchFixtureMenu" })))
            .TheTest
            .ShouldPass<MenuOutcome>((because, outcome) =>
            {
                string text = outcome.Bare?.Text ?? string.Empty;
                because.ItsTrue("bam fixture answers with the menu's usage", text.Contains("Usage: bam fixture"));
                because.ItsTrue("the menu listing names its commands", text.Contains("another") && text.Contains("zeta"));
                because.ItsFalse("the menu listing leaves out other menus", text.Contains("generate"));
                because.ItsTrue("--help gives the same answer", outcome.HelpFlag?.Text == text);
                because.ItsTrue("-H, in any case, gives the same answer", outcome.ShortFlag?.Text == text);
                because.ItsTrue("help fixture gives the same answer", outcome.HelpFirst?.Text == text);
                because.ItsTrue("the container type name resolves the menu, as the broker does", outcome.ByTypeName?.Text == text);
                because.ItsTrue("every way exits 0", new HelpAnswer?[] { outcome.Bare, outcome.HelpFlag, outcome.ShortFlag, outcome.HelpFirst, outcome.ByTypeName }.All(answer => answer?.ExitCode == 0));
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void LeaveCommandsAndToolsToTheBroker()
        {
            When.A<CommandHelp>("leaves real commands and tools to the broker, and answers a subcommand's --help",
                CreateHelp("db"),
                (help) => new BrokerOutcome(
                    help.Answer(new string[] { "fixture", "another" }),
                    help.Answer(new string[] { "fixture", "another", "--help" }),
                    help.Answer(new string[] { "db" }),
                    help.Answer(new string[] { "db", "--help" }),
                    help.Answer(new string[] { "help", "db" }),
                    help.Answer(new string[] { "fixture", "another", "help" })))
            .TheTest
            .ShouldPass<BrokerOutcome>((because, outcome) =>
            {
                because.ItsTrue("a menu command is left to the broker", outcome.Command == null);
                because.ItsTrue("a subcommand's --help lists its menu, since the broker has no help", outcome.CommandHelpFlag?.ExitCode == 0 && (outcome.CommandHelpFlag?.Text.Contains("Usage: bam fixture") ?? false));
                because.ItsTrue("a bare 'help' after a subcommand is left to the broker, since it could be a value", outcome.HelpWordAsValue == null);
                because.ItsTrue("a tool with no arguments is left to the broker", outcome.Tool == null);
                because.ItsTrue("a tool's --help is left to the tool", outcome.ToolHelpFlag == null);
                because.ItsTrue("help <tool> points at the tool's own help", outcome.HelpForTool?.ExitCode == 0 && (outcome.HelpForTool?.Text.Contains("bam db --help") ?? false));
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RefuseAnUnknownCommandWithTheListing()
        {
            When.A<CommandHelp>("refuses an unknown command and prints the listing",
                CreateHelp(),
                (help) => new UnknownOutcome(
                    help.Answer(new string[] { "nope" }),
                    help.Answer(new string[] { "nope", "--help" }),
                    help.Answer(new string[] { "help", "nope" }),
                    help.Answer(new string[] { "Fixture" }),
                    help.Answer(null)))
            .TheTest
            .ShouldPass<UnknownOutcome>((because, outcome) =>
            {
                because.ItsTrue("an unknown command exits 1", outcome.Bare?.ExitCode == 1);
                because.ItsTrue("the answer names the unknown command", outcome.Bare?.Text.Contains("Unknown command 'nope'") ?? false);
                because.ItsTrue("the answer includes the listing", outcome.Bare?.Text.Contains("Commands:") ?? false);
                because.ItsTrue("nope --help exits 1 too", outcome.HelpFlag?.ExitCode == 1);
                because.ItsTrue("help nope exits 1 too", outcome.HelpFirst?.ExitCode == 1);
                because.ItsTrue("menu names match case-sensitively, as the broker matches them", outcome.WrongCase?.ExitCode == 1);
                because.ItsTrue("null arguments answer like no arguments", outcome.NullArguments?.ExitCode == 0 && (outcome.NullArguments?.Text.Contains("Commands:") ?? false));
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void MarkAToolHiddenByAMenuOfTheSameName()
        {
            When.A<CommandHelp>("marks a toolkit tool that a menu of the same name hides",
                CreateHelp("fixture", "db"),
                (help) => new HiddenOutcome(help.ToolNames.ToList(), help.HiddenToolNames.ToList(), help.Render(), help.Answer(new string[] { "fixture" })))
            .TheTest
            .ShouldPass<HiddenOutcome>((because, outcome) =>
            {
                because.ItsTrue("the hidden tool isn't listed as runnable", !outcome.Runnable.Contains("fixture") && outcome.Runnable.Contains("db"));
                because.ItsTrue("the hidden tool is recorded", outcome.Hidden.Count == 1 && outcome.Hidden[0] == "fixture");
                because.ItsTrue("the listing says why it won't run", outcome.Text.Contains("fixture (not run: the 'fixture' command has the same name)"));
                because.ItsTrue("bam fixture still lists the menu", outcome.MenuAnswer?.ExitCode == 0 && (outcome.MenuAnswer?.Text.Contains("Usage: bam fixture") ?? false));
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void MarkAToolHiddenByABuiltInOfTheSameName()
        {
            BuiltInCommand license = new BuiltInCommand("license", "Print the license", "Usage: bam license");
            When.A<CommandHelp>("marks a toolkit tool that a built-in command of the same name hides",
                CreateHelp(new BuiltInCommand[] { license }, "license", "db"),
                (help) => new HiddenOutcome(help.ToolNames.ToList(), help.HiddenToolNames.ToList(), help.Render(), help.Answer(new string[] { "license" })))
            .TheTest
            .ShouldPass<HiddenOutcome>((because, outcome) =>
            {
                because.ItsTrue("the hidden tool isn't listed as runnable", !outcome.Runnable.Contains("license") && outcome.Runnable.Contains("db"));
                because.ItsTrue("the hidden tool is recorded", outcome.Hidden.Count == 1 && outcome.Hidden[0] == "license");
                because.ItsTrue($"the listing says why it won't run ({outcome.Text})", outcome.Text.Contains("license (not run: the 'license' command has the same name)"));
                because.ItsTrue("bam license answers with the built-in's usage", outcome.MenuAnswer?.ExitCode == 0 && (outcome.MenuAnswer?.Text.Contains("Usage: bam license") ?? false));
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void SayNoneWhenThereIsNothingToList()
        {
            When.A<CommandHelp>("says none when there are no menus or tools",
                new CommandHelp(new IMenu[] { }, new string[] { " ", "" }),
                (help) => help.Render())
            .TheTest
            .ShouldPass<string>((because, text) =>
            {
                because.ItsTrue("the listing says there are no commands", text.Contains("(none)"));
                because.ItsFalse("blank tool names are dropped, so there's no Tools section", text.Contains("Tools:"));
            })
            .SoBeHappy()
            .UnlessItFailed();
        }

        private static CommandHelp CreateHelp(params string[] toolNames)
        {
            return CreateHelp(new BuiltInCommand[] { }, toolNames);
        }

        private static CommandHelp CreateHelp(IEnumerable<BuiltInCommand> builtIns, params string[] toolNames)
        {
            IMenuProvider menuProvider = BamConsoleContext.Current.ServiceRegistry.Get<IMenuProvider>();
            IEnumerable<MenuSpecs> specs = new MenuSpecs[] { new MenuSpecs(typeof(DispatchFixtureMenu), typeof(ConsoleCommandAttribute)) }
                .Concat(MenuSpecs.Scan(typeof(GenerateMenuContainer).Assembly));
            List<IMenu> menus = specs.SelectMany(spec => spec.CreateMenus(menuProvider)).ToList();
            return new CommandHelp(menus, toolNames, builtIns);
        }

        private sealed record HiddenOutcome(List<string> Runnable, List<string> Hidden, string Text, HelpAnswer? MenuAnswer);

        private sealed record ListingOutcome(HelpAnswer? NoArguments, HelpAnswer? HelpFlag, HelpAnswer?[] Doubled);

        private sealed record MenuOutcome(HelpAnswer? Bare, HelpAnswer? HelpFlag, HelpAnswer? ShortFlag, HelpAnswer? HelpFirst, HelpAnswer? ByTypeName);

        private sealed record BrokerOutcome(HelpAnswer? Command, HelpAnswer? CommandHelpFlag, HelpAnswer? Tool, HelpAnswer? ToolHelpFlag, HelpAnswer? HelpForTool, HelpAnswer? HelpWordAsValue);

        private sealed record UnknownOutcome(HelpAnswer? Bare, HelpAnswer? HelpFlag, HelpAnswer? HelpFirst, HelpAnswer? WrongCase, HelpAnswer? NullArguments);
    }
}
