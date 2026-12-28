using System.Text;
using System.Text.RegularExpressions;
using Bam.Console;
using Bam.DependencyInjection;
using Bam.Legal;
using Bam.Shell;
using Bam.Test;
using Bam.Tests.TestClasses;

namespace Bam.Tests.Unit
{
    /// <summary>
    /// <c>bam --version</c> and <c>bam license [--third-party]</c> (bamtk#580): the notices, the shipped files printed byte
    /// for byte, a missing file reported by name, and where the files are found for a build and an installed tool.
    /// </summary>
    [UnitTestMenu("LegalNotices should")]
    public class LegalNoticesShould : UnitTestMenuContainer
    {
        // CRLF, a non-ASCII character and no final new line: printing must not normalise any of them.
        private static readonly byte[] LicenseBytes = Encoding.UTF8.GetBytes("Copyright (C) 2015-2026 Bryan Apellanes\r\n\r\n  GPL text \u00a9\n  last line");
        private static readonly byte[] NoticesBytes = Encoding.UTF8.GetBytes("Third-party notices\n\nSome.Library: MIT\n");

        public LegalNoticesShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void PrintTheVersionCopyrightAndNoWarrantyNotice()
        {
            try
            {
                When.A<LegalNoticesScenario>("prints the version, the copyright line and the GPL's no-warranty notice naming bam license", (scenario) =>
                    {
                        RunResult version = Run(TempFolder(), "--version");
                        return new VersionOutcome(version, LegalNotices.GetToolVersion());
                    })
                    .TheTest
                    .ShouldPass<VersionOutcome>((because, outcome) =>
                    {
                        string[] lines = outcome.Version.Output.Split(Environment.NewLine);
                        because.ItsTrue($"--version exits 0 ({outcome.Version.ExitCode})", outcome.Version.ExitCode == 0);
                        because.ItsTrue($"the first line is the version and copyright ({lines[0]})", lines[0] == "bam-toolkit 9.8.7, Copyright (C) 2015-2026 Bryan Apellanes");
                        because.ItsTrue("then the no-warranty line naming bam license", lines[1] == "This program comes with ABSOLUTELY NO WARRANTY; for details type `bam license'.");
                        because.ItsTrue("then the redistribution lines", lines[2] == "This is free software, and you are welcome to redistribute it" && lines[3] == "under certain conditions; type `bam license' for details.");
                        because.ItsTrue("and nothing else", lines.Length == 5 && lines[4].Length == 0);
                        because.ItsTrue($"nothing goes to standard error ({outcome.Version.Error})", outcome.Version.Error.Length == 0);
                        because.ItsTrue($"the tool's own version is the package version, not 0.0.0 ({outcome.ToolVersion})", Regex.IsMatch(outcome.ToolVersion, @"^\d+\.\d+\.\d+") && outcome.ToolVersion != "0.0.0");
                    })
                    .SoBeHappy()
                    .UnlessItFailed();
            }
            finally
            {
                DeleteTempFolders();
            }
        }

        [UnitTest(RunSynchronously = true)]
        public void PrintTheShippedFilesByteForByte()
        {
            try
            {
                When.A<LegalNoticesScenario>("prints LICENSE and the third-party notices exactly as shipped", (scenario) =>
                    {
                        string folder = TempFolder();
                        File.WriteAllBytes(Path.Combine(folder, LegalNoticeFiles.License), LicenseBytes);
                        File.WriteAllBytes(Path.Combine(folder, LegalNoticeFiles.ThirdPartyNotices), NoticesBytes);
                        return new PrintOutcome(
                            Run(folder, "license"),
                            Run(folder, "license", "--third-party"),
                            Run(folder, "license", "/third-party"),
                            Run(folder, "license", "--path"),
                            Run(folder, "license", "--path", "--third-party"),
                            Run(folder, "license", "--path", "--path"),
                            folder);
                    })
                    .TheTest
                    .ShouldPass<PrintOutcome>((because, outcome) =>
                    {
                        because.ItsTrue($"bam license exits 0 ({outcome.License.ExitCode}: {outcome.License.Error})", outcome.License.ExitCode == 0);
                        because.ItsTrue("and prints LICENSE byte for byte", outcome.License.Bytes.SequenceEqual(LicenseBytes));
                        because.ItsTrue($"bam license --third-party exits 0 ({outcome.ThirdParty.ExitCode}: {outcome.ThirdParty.Error})", outcome.ThirdParty.ExitCode == 0);
                        because.ItsTrue("and prints the notices byte for byte", outcome.ThirdParty.Bytes.SequenceEqual(NoticesBytes));
                        because.ItsTrue("the Windows-style /third-party works too", outcome.WindowsStyle.ExitCode == 0 && outcome.WindowsStyle.Bytes.SequenceEqual(NoticesBytes));
                        because.ItsTrue($"--path prints LICENSE's full path and a new line ({outcome.LicensePath.Output})", outcome.LicensePath.ExitCode == 0 && outcome.LicensePath.Output == Path.Combine(outcome.Folder, LegalNoticeFiles.License) + Environment.NewLine);
                        because.ItsTrue($"--path with --third-party, in either order, prints the notices' path ({outcome.NoticesPath.Output})", outcome.NoticesPath.ExitCode == 0 && outcome.NoticesPath.Output == Path.Combine(outcome.Folder, LegalNoticeFiles.ThirdPartyNotices) + Environment.NewLine);
                        because.ItsTrue($"a repeated option is rejected by name ({outcome.Repeated.Error})", outcome.Repeated.ExitCode == 1 && outcome.Repeated.Bytes.Length == 0 && outcome.Repeated.Error.StartsWith("bam license: '--path' is given more than once.", StringComparison.Ordinal));
                    })
                    .SoBeHappy()
                    .UnlessItFailed();
            }
            finally
            {
                DeleteTempFolders();
            }
        }

        [UnitTest(RunSynchronously = true)]
        public void WriteTextInTheTextWritersEncoding()
        {
            try
            {
                When.A<LegalNoticesScenario>("writes --path, the version and the usage through the text writer, in its encoding, and files as raw bytes", (scenario) =>
                    {
                        // A user name such as José puts a non-ASCII character in a global tool's path.
                        string folder = Path.Combine(TempFolder(), "Jos\u00e9");
                        Directory.CreateDirectory(folder);
                        File.WriteAllBytes(Path.Combine(folder, LegalNoticeFiles.License), LicenseBytes);
                        return new EncodingOutcome(
                            RunLatin1(folder, "license", "--path"),
                            RunLatin1(folder, "--version"),
                            RunLatin1(folder, "license", "--help"),
                            RunLatin1(folder, "license"),
                            Path.Combine(folder, LegalNoticeFiles.License));
                    })
                    .TheTest
                    .ShouldPass<EncodingOutcome>((because, outcome) =>
                    {
                        string printed = Encoding.Latin1.GetString(outcome.Path.Text);
                        because.ItsTrue($"--path exits 0 ({outcome.Path.ExitCode}: {outcome.Path.Error})", outcome.Path.ExitCode == 0);
                        because.ItsTrue($"the path is encoded as the writer's Latin-1 ({printed})", printed == outcome.Expected + Environment.NewLine);
                        because.ItsTrue("so \u00e9 is the single byte E9, not UTF-8's C3 A9", outcome.Path.Text.Contains((byte)0xE9) && !outcome.Path.Text.Contains((byte)0xC3));
                        because.ItsTrue("the path read back names the file", File.Exists(printed.TrimEnd()));
                        because.ItsTrue("nothing text goes to the raw stream", outcome.Path.Raw.Length == 0 && outcome.Version.Raw.Length == 0 && outcome.Usage.Raw.Length == 0);
                        because.ItsTrue("the version goes through the writer", Encoding.Latin1.GetString(outcome.Version.Text).StartsWith("bam-toolkit 9.8.7, ", StringComparison.Ordinal));
                        because.ItsTrue("so does the usage", Encoding.Latin1.GetString(outcome.Usage.Text) == LegalNotices.Usage);
                        because.ItsTrue("the file still goes to the raw stream byte for byte, whatever the writer's encoding", outcome.File.ExitCode == 0 && outcome.File.Raw.SequenceEqual(LicenseBytes) && outcome.File.Text.Length == 0);
                    })
                    .SoBeHappy()
                    .UnlessItFailed();
            }
            finally
            {
                DeleteTempFolders();
            }
        }

        [UnitTest(RunSynchronously = true)]
        public void ReportAMissingFileByNameAndExitNonZero()
        {
            try
            {
                When.A<LegalNoticesScenario>("names a missing or empty file and exits 1, printing nothing to standard output", (scenario) =>
                    {
                        string empty = TempFolder();
                        string folder = TempFolder();
                        File.WriteAllBytes(Path.Combine(empty, LegalNoticeFiles.License), new byte[] { });
                        return new MissingOutcome(Run(folder, "license"), Run(folder, "license", "--third-party"), Run(empty, "license"), Run(folder, "license", "--third-party", "--path"), folder);
                    })
                    .TheTest
                    .ShouldPass<MissingOutcome>((because, outcome) =>
                    {
                        because.ItsTrue($"a missing LICENSE exits 1 ({outcome.License.ExitCode})", outcome.License.ExitCode == 1);
                        because.ItsTrue($"and names it ({outcome.License.Error})", outcome.License.Error.Contains("bam license: LICENSE wasn't found.", StringComparison.Ordinal));
                        because.ItsTrue("and the folder it looked in", outcome.License.Error.Contains(outcome.Folder, StringComparison.Ordinal));
                        because.ItsTrue("with nothing on standard output", outcome.License.Bytes.Length == 0);
                        because.ItsTrue($"missing notices exit 1 and are named ({outcome.ThirdParty.Error})", outcome.ThirdParty.ExitCode == 1 && outcome.ThirdParty.Error.Contains($"bam license: {LegalNoticeFiles.ThirdPartyNotices} wasn't found.", StringComparison.Ordinal) && outcome.ThirdParty.Bytes.Length == 0);
                        because.ItsTrue($"--path for a missing file exits 1 and names it, printing no path ({outcome.MissingPath.Error})", outcome.MissingPath.ExitCode == 1 && outcome.MissingPath.Error.Contains($"{LegalNoticeFiles.ThirdPartyNotices} wasn't found.", StringComparison.Ordinal) && outcome.MissingPath.Bytes.Length == 0);
                        because.ItsTrue($"an empty LICENSE exits 1 and says so ({outcome.Empty.Error})", outcome.Empty.ExitCode == 1 && outcome.Empty.Error.Contains("is empty.", StringComparison.Ordinal) && outcome.Empty.Bytes.Length == 0);
                    })
                    .SoBeHappy()
                    .UnlessItFailed();
            }
            finally
            {
                DeleteTempFolders();
            }
        }

        [UnitTest(RunSynchronously = true)]
        public void AnswerOnlyItsOwnArguments()
        {
            try
            {
                When.A<LegalNoticesScenario>("prints usage for --help, rejects an unknown option, and leaves every other command to the CLI", (scenario) =>
                    {
                        string folder = TempFolder();
                        return new ArgumentsOutcome(
                            Run(folder, "license", "--help"),
                            Run(folder, "license", "--bogus"),
                            Run(folder, "license", "--third-party", "--bogus"),
                            Run(folder, "license", "--third-party", "--help"),
                            Run(folder, "catalog", "check"),
                            Run(folder, "License"),
                            Run(folder));
                    })
                    .TheTest
                    .ShouldPass<ArgumentsOutcome>((because, outcome) =>
                    {
                        because.ItsTrue($"license --help prints the usage, exit 0 ({outcome.Help.Output})", outcome.Help.ExitCode == 0 && outcome.Help.Output.StartsWith("Usage: bam license [--third-party]", StringComparison.Ordinal));
                        because.ItsTrue($"an unknown option exits 1 with the usage ({outcome.Unknown.Error})", outcome.Unknown.ExitCode == 1 && outcome.Unknown.Error.Contains("unknown argument '--bogus'", StringComparison.Ordinal) && outcome.Unknown.Error.Contains("Usage: bam license", StringComparison.Ordinal));
                        because.ItsTrue($"a valid option beside an unknown one isn't named as unknown ({outcome.Mixed.Error})", outcome.Mixed.ExitCode == 1 && outcome.Mixed.Error.StartsWith("bam license: unknown argument '--bogus'.", StringComparison.Ordinal));
                        because.ItsTrue($"--help after an option prints the usage, exit 0 ({outcome.LateHelp.Output})", outcome.LateHelp.ExitCode == 0 && outcome.LateHelp.Output == LegalNotices.Usage);
                        because.ItsTrue("another command is left to the CLI", outcome.Other.ExitCode == null && outcome.Other.Bytes.Length == 0);
                        because.ItsTrue("the command is matched case-sensitively, as the broker matches menus", outcome.WrongCase.ExitCode == null);
                        because.ItsTrue("no arguments are left to the help listing", outcome.None.ExitCode == null);
                    })
                    .SoBeHappy()
                    .UnlessItFailed();
            }
            finally
            {
                DeleteTempFolders();
            }
        }

        [UnitTest(RunSynchronously = true)]
        public void FindFilesBesideABuildOrAtAToolPackageRoot()
        {
            try
            {
                When.A<LegalNoticesScenario>("looks beside the assemblies, then at the package root of a tools/<tfm>/<rid> install", (scenario) =>
                    {
                        string root = TempFolder();

                        // A global or local tool: <package root>/tools/net10.0/any, with LICENSE at the package root.
                        string packageRoot = Path.Combine(root, "bam-toolkit", "2.0.0");
                        string installed = Path.Combine(packageRoot, "tools", "net10.0", "any");
                        Directory.CreateDirectory(installed);
                        File.WriteAllBytes(Path.Combine(packageRoot, LegalNoticeFiles.License), LicenseBytes);
                        ShippedFileLocator tool = new ShippedFileLocator(installed + Path.DirectorySeparatorChar);

                        // A build: bin/Debug/net10.0 with LICENSE copied beside the assemblies, and a decoy three folders up.
                        string build = Path.Combine(root, "bam", "bin", "Debug", "net10.0");
                        Directory.CreateDirectory(build);
                        File.WriteAllBytes(Path.Combine(build, LegalNoticeFiles.License), LicenseBytes);
                        File.WriteAllBytes(Path.Combine(root, "bam", LegalNoticeFiles.ThirdPartyNotices), NoticesBytes);
                        ShippedFileLocator built = new ShippedFileLocator(build);

                        // The running test's own build: bam's LICENSE is copied into it.
                        ShippedFileLocator running = new ShippedFileLocator();
                        string? runningLicense = running.Find(LegalNoticeFiles.License);
                        string runningText = runningLicense == null ? string.Empty : File.ReadAllText(runningLicense);

                        return new LocatorOutcome(
                            tool.Folders,
                            tool.Find(LegalNoticeFiles.License),
                            tool.Find(LegalNoticeFiles.ThirdPartyNotices),
                            built.Folders,
                            built.Find(LegalNoticeFiles.License),
                            built.Find(LegalNoticeFiles.ThirdPartyNotices),
                            installed,
                            packageRoot,
                            build,
                            runningText,
                            Catch(() => tool.Find("../LICENSE")));
                    })
                    .TheTest
                    .ShouldPass<LocatorOutcome>((because, outcome) =>
                    {
                        because.ItsTrue($"an installed tool searches its folder, then the package root ({string.Join(", ", outcome.ToolFolders)})", outcome.ToolFolders.Count == 2 && outcome.ToolFolders[0] == outcome.Installed && outcome.ToolFolders[1] == outcome.PackageRoot);
                        because.ItsTrue($"and finds LICENSE at the package root ({outcome.ToolLicense})", outcome.ToolLicense == Path.Combine(outcome.PackageRoot, LegalNoticeFiles.License));
                        because.ItsTrue("a file in neither place isn't found", outcome.ToolNotices == null);
                        because.ItsTrue($"a build searches only its own folder ({string.Join(", ", outcome.BuildFolders)})", outcome.BuildFolders.Count == 1 && outcome.BuildFolders[0] == outcome.Build);
                        because.ItsTrue("and finds the LICENSE copied there", outcome.BuildLicense == Path.Combine(outcome.Build, LegalNoticeFiles.License));
                        because.ItsTrue("but not a file three folders up", outcome.BuildNotices == null);
                        because.ItsTrue("the real build output carries bam's LICENSE", outcome.RunningLicense.StartsWith("Copyright (C) 2015-2026 Bryan Apellanes", StringComparison.Ordinal) && outcome.RunningLicense.Contains("GNU GENERAL PUBLIC LICENSE", StringComparison.Ordinal));
                        because.ItsTrue($"only a bare file name is accepted ({outcome.PathRejected})", outcome.PathRejected.Contains("isn't a file name", StringComparison.Ordinal));
                    })
                    .SoBeHappy()
                    .UnlessItFailed();
            }
            finally
            {
                DeleteTempFolders();
            }
        }

        [UnitTest(RunSynchronously = true)]
        public void ListLicenseInTheHelp()
        {
            BuiltInCommand license = new BuiltInCommand(LegalNotices.LicenseCommand, "Print the license", LegalNotices.Usage);
            When.A<CommandHelp>("lists the license command with the menus and answers 'bam help license' with its usage",
                new CommandHelp(new IMenu[] { MenuOf<DispatchFixtureMenu>() }, new string[] { }, new BuiltInCommand[] { license }),
                (help) => new HelpOutcome(help.Render(), help.Answer(new string[] { "help", "license" }), help.Answer(new string[] { "--help", "license" })))
                .TheTest
                .ShouldPass<HelpOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the listing shows license with its description ({outcome.Listing})", outcome.Listing.Contains("  license", StringComparison.Ordinal) && outcome.Listing.Contains("Print the license", StringComparison.Ordinal));
                    because.ItsTrue("and the --version usage", outcome.Listing.Contains("  bam --version", StringComparison.Ordinal));
                    because.ItsTrue("in name order with the menus", outcome.Listing.IndexOf("  fixture", StringComparison.Ordinal) < outcome.Listing.IndexOf("  license", StringComparison.Ordinal));
                    because.ItsTrue($"bam help license prints the usage, exit 0 ({outcome.HelpLicense?.Text})", outcome.HelpLicense?.ExitCode == 0 && outcome.HelpLicense.Text == LegalNotices.Usage);
                    because.ItsTrue("so does bam --help license", outcome.FlagLicense?.ExitCode == 0 && outcome.FlagLicense.Text == LegalNotices.Usage);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        private static IMenu MenuOf<T>()
        {
            IMenuProvider menuProvider = BamConsoleContext.Current.ServiceRegistry.Get<IMenuProvider>();
            return new MenuSpecs(typeof(T), typeof(ConsoleCommandAttribute)).CreateMenus(menuProvider).First();
        }

        // Like Program, text and files share one stream: text through a UTF-8 writer over it, files copied to it raw.
        private static RunResult Run(string folder, params string[] args)
        {
            MemoryStream output = new MemoryStream();
            StringWriter error = new StringWriter();
            int? exitCode;
            using (StreamWriter text = new StreamWriter(output, new UTF8Encoding(false), 1024, true) { AutoFlush = true })
            {
                exitCode = new LegalNotices("9.8.7", new ShippedFileLocator(folder), output, text, error).Run(args);
            }

            byte[] bytes = output.ToArray();
            return new RunResult(exitCode, bytes, Encoding.UTF8.GetString(bytes), error.ToString());
        }

        // A console whose encoding isn't UTF-8, with the raw stream kept apart so each can be checked on its own.
        private static SplitResult RunLatin1(string folder, params string[] args)
        {
            MemoryStream raw = new MemoryStream();
            MemoryStream textBytes = new MemoryStream();
            StringWriter error = new StringWriter();
            int? exitCode;
            using (StreamWriter text = new StreamWriter(textBytes, Encoding.Latin1, 1024, true))
            {
                exitCode = new LegalNotices("9.8.7", new ShippedFileLocator(folder), raw, text, error).Run(args);
            }

            return new SplitResult(exitCode, raw.ToArray(), textBytes.ToArray(), error.ToString());
        }

        private static readonly List<string> TempFolders = new List<string>();

        private static string TempFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "bam-legal-notices-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            TempFolders.Add(folder);
            return folder;
        }

        private static void DeleteTempFolders()
        {
            foreach (string folder in TempFolders)
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (IOException)
                {
                    // Best effort: a folder still in use is left for the system's temp cleanup.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            TempFolders.Clear();
        }

        private static string Catch(Func<string?> action)
        {
            try
            {
                return action() ?? string.Empty;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public sealed class LegalNoticesScenario
        {
        }

        private sealed record RunResult(int? ExitCode, byte[] Bytes, string Output, string Error);

        private sealed record SplitResult(int? ExitCode, byte[] Raw, byte[] Text, string Error);

        private sealed record EncodingOutcome(SplitResult Path, SplitResult Version, SplitResult Usage, SplitResult File, string Expected);

        private sealed record VersionOutcome(RunResult Version, string ToolVersion);

        private sealed record PrintOutcome(RunResult License, RunResult ThirdParty, RunResult WindowsStyle, RunResult LicensePath, RunResult NoticesPath, RunResult Repeated, string Folder);

        private sealed record MissingOutcome(RunResult License, RunResult ThirdParty, RunResult Empty, RunResult MissingPath, string Folder);

        private sealed record ArgumentsOutcome(RunResult Help, RunResult Unknown, RunResult Mixed, RunResult LateHelp, RunResult Other, RunResult WrongCase, RunResult None);

        private sealed record LocatorOutcome(
            IReadOnlyList<string> ToolFolders,
            string? ToolLicense,
            string? ToolNotices,
            IReadOnlyList<string> BuildFolders,
            string? BuildLicense,
            string? BuildNotices,
            string Installed,
            string PackageRoot,
            string Build,
            string RunningLicense,
            string PathRejected);

        private sealed record HelpOutcome(string Listing, HelpAnswer? HelpLicense, HelpAnswer? FlagLicense);
    }
}
