using Bam.Catalog.Cli;
using Bam.Command;
using Bam.Console;
using Bam.DependencyInjection;
using Bam.Services;
using Bam.Shell;
using Bam.Test;

namespace Bam.Tests.Unit
{
    /// <summary><c>bam catalog check</c> (bamtk#517): the output and exit code for a sound, a broken and a missing catalog.</summary>
    [UnitTestMenu("CatalogCheckCommand should")]
    public class CatalogCheckCommandShould : UnitTestMenuContainer
    {
        private const string Sound = """
            {
              // comments are allowed, as in the real catalog.json
              "applications": [ { "handle": "logger", "name": "Logger" }, { "handle": "identity", "name": "Identity" } ],
              "products": [ { "handle": "lumberjack", "name": "Lumberjack", "applications": [ "logger" ] } ],
              "skus": [ { "handle": "lumberjack-1gb", "name": "1GB", "product": "lumberjack", "quantity": 1, "unit": "GB per workstation", "interval": "month" } ],
              "bundles": [ { "handle": "essential", "name": "Essential", "skus": [ "lumberjack-1gb" ] } ],
              "domains": [ { "name": "lumberjack.live", "roles": [ "product" ], "mainRole": "product", "status": "live", "product": "lumberjack" } ]
            }
            """;

        private const string Broken = """
            {
              "applications": [ { "handle": "logger", "name": "Logger" }, { "handle": "logger", "name": "Logger again" } ],
              "products": [ { "handle": "lumberjack", "name": "Lumberjack", "applications": [ "logger" ] } ],
              "skus": [ { "handle": "lumberjack-1gb", "name": "1GB", "product": "lumberjacks", "quantity": 1, "unit": "GB", "interval": "month" } ],
              "bundles": [ { "handle": "essential", "name": "Essential", "skus": [ "nope" ] } ],
              "domains": []
            }
            """;

        public CatalogCheckCommandShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void SaySoundBrokenOrMissingAndPrintFileTextSafely()
        {
            When.A<CatalogCheckScenario>("says a sound catalog is sound, lists a broken one's problems, and reports a missing or unreadable file", (scenario) =>
                {
                    string folder = TempFolder();
                    string sound = Write(folder, "sound.json", Sound);
                    string broken = Write(folder, "broken.json", Broken);
                    string unreadable = Write(folder, "unreadable.json", "{ \"applications\": [ ");
                    string misspelt = Write(folder, "misspelt.json", "{ \"aplications\": [] }");
                    string hostile = Write(folder, "hostile.json", Broken.Replace("\"nope\"", "\"no\\u001b[31mpe\"", StringComparison.Ordinal));

                    CheckRun soundRun = Run(sound);
                    CheckRun brokenRun = Run(broken);
                    CheckRun missingRun = Run(Path.Combine(folder, "missing.json"));
                    CheckRun unreadableRun = Run(unreadable);
                    CheckRun misspeltRun = Run(misspelt);
                    CheckRun hostileRun = Run(hostile);
                    string blank = Catch(() => new CatalogCheckCommand(new Bam.Catalog.CatalogRules(), new StringWriter()).Check(" "));
                    return new CheckOutcome(soundRun, brokenRun, missingRun, unreadableRun, misspeltRun, hostileRun, blank);
                })
                .TheTest
                .ShouldPass<CheckOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a sound catalog has no problems ({outcome.Sound.Output})", outcome.Sound.Problems == 0);
                    because.ItsTrue("and says what it holds", outcome.Sound.Output.Contains("is sound: 2 applications, 1 product, 1 SKU, 1 bundle and 1 domain.", StringComparison.Ordinal));
                    because.ItsTrue("and warns, without a problem, about each application that leaves customerAddresses out", outcome.Sound.Output.Contains("Warning: application logger: It has no customerAddresses, so it's read as product-host", StringComparison.Ordinal) && outcome.Sound.Output.Contains("Warning: application identity: It has no customerAddresses", StringComparison.Ordinal));
                    because.ItsTrue($"a broken catalog prints no warnings, only its problems", !outcome.Broken.Output.Contains("Warning:", StringComparison.Ordinal));
                    because.ItsTrue($"a broken catalog lists each problem ({outcome.Broken.Output})", outcome.Broken.Problems == 3 && outcome.Broken.Output.Contains("has 3 problems:", StringComparison.Ordinal));
                    because.ItsTrue("including the duplicate handle", outcome.Broken.Output.Contains("- application logger: Another application already has the handle 'logger'.", StringComparison.Ordinal));
                    because.ItsTrue("the unknown product", outcome.Broken.Output.Contains("- sku lumberjack-1gb: It names product 'lumberjacks', which the catalog doesn't define.", StringComparison.Ordinal));
                    because.ItsTrue("and the unknown SKU", outcome.Broken.Output.Contains("- bundle essential: It names SKU 'nope', which the catalog doesn't define.", StringComparison.Ordinal));
                    because.ItsTrue($"a missing file is a problem ({outcome.Missing.Output})", outcome.Missing.Problems == 1 && outcome.Missing.Output.Contains("There is no missing.json at", StringComparison.Ordinal));
                    because.ItsTrue($"so is a file that isn't JSON ({outcome.Unreadable.Output})", outcome.Unreadable.Problems == 1 && outcome.Unreadable.Output.Contains("unreadable.json can't be read (line", StringComparison.Ordinal));
                    because.ItsTrue($"and a misspelt key ({outcome.Misspelt.Output})", outcome.Misspelt.Problems == 1 && outcome.Misspelt.Output.Contains("aplications", StringComparison.Ordinal));
                    because.ItsTrue($"the file's text is printed without control characters ({outcome.Hostile.Output.Replace("\u001b", "<ESC>", StringComparison.Ordinal)})", !outcome.Hostile.Output.Contains('\u001b') && outcome.Hostile.Output.Contains("'no[31mpe'", StringComparison.Ordinal));
                    because.ItsTrue($"a blank --file asks for one ({outcome.Blank})", outcome.Blank == "Name the catalog file: --file=catalog/catalog.json");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void ExitZeroOnlyForASoundCatalog()
        {
            When.A<CatalogCheckScenario>("exits 0 for a sound catalog and non-zero for a broken or missing one, through the CLI's own dispatch", (scenario) =>
                {
                    string folder = TempFolder();
                    string sound = Write(folder, "catalog.json", Sound);
                    string broken = Write(folder, "broken.json", Broken);
                    ICommandBroker broker = CreateCliBroker();
                    TextWriter console = System.Console.Out;
                    try
                    {
                        System.Console.SetOut(new StringWriter());
                        int soundExit = BamCommandContext.Run(broker, new[] { "catalog", "check", $"--file={sound}" });
                        int spacedExit = BamCommandContext.Run(broker, new[] { "catalog", "check", "--file", sound });
                        int brokenExit = BamCommandContext.Run(broker, new[] { "catalog", "check", $"--file={broken}" });
                        int missingExit = BamCommandContext.Run(broker, new[] { "catalog", "check", $"--file={Path.Combine(folder, "missing.json")}" });
                        int noFileExit = BamCommandContext.Run(broker, new[] { "catalog", "check" });
                        IBrokeredCommandResult failed = broker.BrokerCommand(new[] { "catalog", "check", $"--file={broken}" });
                        string summary = BamCommandContext.GetFailureMessage(failed, new[] { "catalog", "check" });
                        return new ExitOutcome(soundExit, spacedExit, brokenExit, missingExit, noFileExit, summary);
                    }
                    finally
                    {
                        System.Console.SetOut(console);
                    }
                })
                .TheTest
                .ShouldPass<ExitOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a sound catalog exits 0 ({outcome.Sound})", outcome.Sound == 0);
                    because.ItsTrue($"with --file given as a separate argument too ({outcome.Spaced})", outcome.Spaced == 0);
                    because.ItsTrue($"a broken catalog exits non-zero ({outcome.Broken})", outcome.Broken != 0);
                    because.ItsTrue($"so does a missing file ({outcome.Missing})", outcome.Missing != 0);
                    because.ItsTrue($"and no --file at all ({outcome.NoFile})", outcome.NoFile != 0);
                    because.ItsTrue($"the failure is a one-line summary ({outcome.Summary})", outcome.Summary.Contains("The catalog check failed: 3 problems in", StringComparison.Ordinal) && !outcome.Summary.Contains("lumberjacks", StringComparison.Ordinal));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        private static CheckRun Run(string path)
        {
            StringWriter output = new StringWriter();
            IReadOnlyList<string> problems = new CatalogCheckCommand(new Bam.Catalog.CatalogRules(), output).Check(path);
            return new CheckRun(problems.Count, output.ToString());
        }

        private static string Write(string folder, string name, string text)
        {
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, text);
            return path;
        }

        private static string TempFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "bam-catalog-check-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static string Catch(Func<object> action)
        {
            try
            {
                return action().ToString() ?? string.Empty;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>Builds the broker as <c>bam/Program.Configure</c> does, finding menus in the CLI assembly.</summary>
        private static ICommandBroker CreateCliBroker()
        {
            MenuSpecs.LoadList = MenuSpecs.Scan(typeof(CatalogMenuContainer).Assembly).ToList();

            ServiceRegistry serviceRegistry = new ServiceRegistry();
            serviceRegistry.CombineWith(BamConsoleContext.Current.ServiceRegistry);
            serviceRegistry.CombineWith(BamCommandContext.Current.ServiceRegistry);
            serviceRegistry
                .For<ICommandArgumentParser>().Use<CommandArgumentParser>()
                .For<IBrokeredCommandArgumentProvider>().Use<SerializedFileBrokeredCommandArgumentProvider>()
                .For<ICommandBroker>().Use<CompositeCommandBroker>();
            return serviceRegistry.Get<ICommandBroker>();
        }

        public sealed class CatalogCheckScenario
        {
        }

        private sealed record CheckRun(int Problems, string Output);

        private sealed record CheckOutcome(CheckRun Sound, CheckRun Broken, CheckRun Missing, CheckRun Unreadable, CheckRun Misspelt, CheckRun Hostile, string Blank);

        private sealed record ExitOutcome(int Sound, int Spaced, int Broken, int Missing, int NoFile, string Summary);
    }
}
