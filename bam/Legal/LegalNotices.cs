using System.Reflection;
using System.Text;

namespace Bam.Legal
{
    /// <summary>
    /// The legal notices GPL section 5(d) asks an interactive program to show (bamtk#580): <c>bam --version</c> prints the
    /// version, the copyright line and the no-warranty notice; <c>bam license</c> prints the shipped LICENSE and
    /// <c>bam license --third-party</c> the shipped third-party notices, byte for byte (<c>--path</c> prints the file's
    /// full path instead). Nothing is compiled in: a missing
    /// file is reported by name, with exit code 1.
    /// </summary>
    public sealed class LegalNotices
    {
        /// <summary>The option that prints the version and notices.</summary>
        public const string VersionOption = "--version";

        /// <summary>The command that prints the license.</summary>
        public const string LicenseCommand = "license";

        /// <summary>The <c>license</c> option that prints the third-party notices instead.</summary>
        public const string ThirdPartyOption = "--third-party";

        /// <summary>The <c>license</c> option that prints the file's full path instead of its contents.</summary>
        public const string PathOption = "--path";

        /// <summary>The copyright holder and years, as the LICENSE states them.</summary>
        public const string Copyright = "Copyright (C) 2015-2026 Bryan Apellanes";

        /// <summary>
        /// The GPL's own notice for an interactive program (the end of GPL-3.0's "How to Apply These Terms"), with its
        /// <c>show w</c> and <c>show c</c> replaced by the command that shows the license.
        /// </summary>
        public static readonly string[] NoWarrantyLines = new string[]
        {
            "This program comes with ABSOLUTELY NO WARRANTY; for details type `bam license'.",
            "This is free software, and you are welcome to redistribute it",
            "under certain conditions; type `bam license' for details."
        };

        /// <summary>The usage <c>bam license --help</c> prints.</summary>
        public static readonly string Usage = string.Join(Environment.NewLine, new string[]
        {
            "Usage: bam license [--third-party] [--path]",
            "",
            "  bam license                 Print the license (LICENSE) shipped with bam-toolkit.",
            "  bam license --third-party   Print the notices for the third-party libraries it ships ("
                + LegalNoticeFiles.ThirdPartyNotices + ").",
            "  --path                      Print the file's full path instead of its contents.",
            "",
            "The notices are long; page them with: bam license --third-party | more"
        }) + Environment.NewLine;

        private readonly string _version;
        private readonly IShippedFileLocator _locator;
        private readonly Stream _output;
        private readonly TextWriter _text;
        private readonly TextWriter _error;

        /// <summary>
        /// Makes the notices.
        /// </summary>
        /// <param name="version">The package version, for example <c>2.0.0</c>.</param>
        /// <param name="locator">Finds the shipped files.</param>
        /// <param name="output">Where the shipped files go, copied to it unchanged: the standard output stream.</param>
        /// <param name="text">
        /// Where text goes (the version, the usage and a <c>--path</c> path), in the writer's own encoding:
        /// <c>Console.Out</c>, so another program reading the console gets the characters it expects.
        /// </param>
        /// <param name="error">Where a missing file or a wrong argument is reported.</param>
        public LegalNotices(string version, IShippedFileLocator locator, Stream output, TextWriter text, TextWriter error)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(version);
            ArgumentNullException.ThrowIfNull(locator);
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(text);
            ArgumentNullException.ThrowIfNull(error);
            _version = version;
            _locator = locator;
            _output = output;
            _text = text;
            _error = error;
        }

        /// <summary>
        /// Gets the running tool's version: its informational version (the package version), else its assembly version.
        /// </summary>
        /// <returns>The version.</returns>
        public static string GetToolVersion()
        {
            Assembly assembly = typeof(LegalNotices).Assembly;
            string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                return informational;
            }

            return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        /// <summary>
        /// Gets the text <c>bam --version</c> prints: the version and copyright line, then the no-warranty notice.
        /// </summary>
        /// <returns>The text, ending with a new line.</returns>
        public string VersionText()
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine($"bam-toolkit {_version}, {Copyright}");
            foreach (string line in NoWarrantyLines)
            {
                text.AppendLine(line);
            }

            return text.ToString();
        }

        /// <summary>
        /// Runs <c>bam --version</c> or <c>bam license [--third-party] [--path]</c>; any other arguments are left to the rest of the CLI.
        /// </summary>
        /// <param name="arguments">The command-line arguments.</param>
        /// <returns>The exit code, or null when the arguments aren't a legal-notice command.</returns>
        public int? Run(string[]? arguments)
        {
            string[] args = arguments ?? new string[] { };
            if (args.Length == 0)
            {
                return null;
            }

            if (string.Equals(args[0], VersionOption, StringComparison.OrdinalIgnoreCase))
            {
                WriteText(VersionText());
                return 0;
            }

            if (!string.Equals(args[0], LicenseCommand, StringComparison.Ordinal))
            {
                return null;
            }

            string[] options = args.Skip(1).ToArray();
            if ((options.Length == 1 && CommandHelp.IsHelpFlag(options[0])) || options.Any(CommandHelp.IsHelpOption))
            {
                WriteText(Usage);
                return 0;
            }

            string[] unknown = options.Where(option => !IsThirdPartyOption(option) && !IsPathOption(option)).ToArray();
            if (unknown.Length > 0)
            {
                string noun = unknown.Length == 1 ? "argument" : "arguments";
                return Reject($"unknown {noun} {string.Join(", ", unknown.Select(option => $"'{option}'"))}");
            }

            int thirdParty = options.Count(IsThirdPartyOption);
            int pathOnly = options.Count(IsPathOption);
            if (thirdParty > 1 || pathOnly > 1)
            {
                return Reject($"'{(thirdParty > 1 ? ThirdPartyOption : PathOption)}' is given more than once");
            }

            return Print(thirdParty == 1 ? LegalNoticeFiles.ThirdPartyNotices : LegalNoticeFiles.License, pathOnly == 1);
        }

        private int Reject(string problem)
        {
            _error.Write($"bam license: {problem}.{Environment.NewLine}{Environment.NewLine}{Usage}");
            return 1;
        }

        private static bool IsThirdPartyOption(string option)
        {
            return string.Equals(option, ThirdPartyOption, StringComparison.OrdinalIgnoreCase)
                || string.Equals(option, "/third-party", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPathOption(string option)
        {
            return string.Equals(option, PathOption, StringComparison.OrdinalIgnoreCase)
                || string.Equals(option, "/path", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Copies the shipped file to the output unchanged, or with <paramref name="pathOnly"/> writes its full path and a
        /// new line. A missing or empty file is reported on the error writer by name, with exit code 1.
        /// </summary>
        private int Print(string fileName, bool pathOnly)
        {
            string? path = _locator.Find(fileName);
            if (path == null)
            {
                _error.WriteLine($"bam license: {fileName} wasn't found. bam-toolkit ships it beside the tool; looked in:");
                foreach (string folder in _locator.Folders)
                {
                    _error.WriteLine($"  {folder}");
                }

                return 1;
            }

            if (new FileInfo(path).Length == 0)
            {
                _error.WriteLine($"bam license: {path} is empty.");
                return 1;
            }

            if (pathOnly)
            {
                WriteText(path + Environment.NewLine);
                return 0;
            }

            using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                file.CopyTo(_output);
            }

            _output.Flush();
            return 0;
        }

        private void WriteText(string text)
        {
            _text.Write(text);
            _text.Flush();
        }
    }
}
