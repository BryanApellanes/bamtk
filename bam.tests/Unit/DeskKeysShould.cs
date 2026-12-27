using System.Text.Json;
using Bam.Command;
using Bam.Console;
using Bam.Desk;
using Bam.DependencyInjection;
using Bam.Encryption;
using Bam.Protocol.Profile;
using Bam.Services;
using Bam.Shell;
using Bam.Test;

namespace Bam.Tests.Unit
{
    [UnitTestMenu("DeskKeys should")]
    public class DeskKeysShould : UnitTestMenuContainer
    {
        public DeskKeysShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void MakeAKeyAndPrintItsEntryWithNothingPrivate()
        {
            When.A<DeskKeysScenario>("makes a lane's dev key, prints its lanes-file entry on stdout and the rest on stderr, and shows the same entry later (bamtk#557)", (scenario) =>
                {
                    string root = TempRoot();
                    StringWriter output = new StringWriter();
                    StringWriter info = new StringWriter();
                    DeskKeys keys = Keys(root, "VivoBook", output, info);
                    DeskKeyEntry made = keys.Create("client", "dev", null, false);
                    string printed = output.ToString();
                    StringWriter shownOutput = new StringWriter();
                    DeskKeyEntry shown = Keys(root, "VivoBook", shownOutput, new StringWriter()).Show("client", "dev", null);

                    using JsonDocument json = JsonDocument.Parse(printed);
                    string fields = string.Join(",", json.RootElement.EnumerateObject().Select(property => property.Name));
                    string everything = printed + info + shownOutput + string.Join("", Directory.GetFiles(root, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText));
                    string[] keyFiles = Directory.GetFiles(Path.Combine(root, "dev"), "*.pem");
                    bool privateKept = keyFiles.Length == 2 && keyFiles.All(path => File.ReadAllText(path).Contains("PRIVATE KEY", StringComparison.Ordinal));
                    return new MadeOutcome(made, shown, fields, json.RootElement.GetProperty("fingerprint").GetString(), PublicKeyFingerprint.Of(made.PublicKey),
                        info.ToString(), everything.Contains("PRIVATE", StringComparison.Ordinal), privateKept, made.PublicKey.Contains('\r'));
                })
                .TheTest
                .ShouldPass<MadeOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the default handle is lane.machine.level, lower case ({outcome.Made.Handle})", outcome.Made.Handle == "client.vivobook.dev");
                    because.ItsTrue("the entry names the lane and level", outcome.Made.Lane == "client" && outcome.Made.Level == "dev");
                    because.ItsTrue($"stdout is the entry, fields in the agreed order ({outcome.Fields})", outcome.Fields == "lane,handle,level,publicKey,fingerprint");
                    because.ItsTrue("the printed fingerprint is the entry's", outcome.PrintedFingerprint == outcome.Made.Fingerprint);
                    because.ItsTrue("the fingerprint is the canonical one for the public key, as the desk recomputes it", outcome.Recomputed == outcome.Made.Fingerprint);
                    because.ItsTrue("the public key is the ECC key", outcome.Made.PublicKey.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal));
                    because.ItsTrue("the PEM's line breaks are \\n on every platform", !outcome.PemHasCarriageReturn);
                    because.ItsTrue($"stderr names the level and the lane ({outcome.Info})", outcome.Info.Contains("Level: dev.", StringComparison.Ordinal) && outcome.Info.Contains("Lane: client.", StringComparison.Ordinal));
                    because.ItsTrue("show gives the same entry", outcome.Shown == outcome.Made);
                    because.ItsTrue("nothing printed or written beside the keys holds a private key", !outcome.AnythingPrivate);
                    because.ItsTrue("the private halves are kept in the level's folder", outcome.PrivateKept);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RefuseToReplaceAKeyUnlessTold()
        {
            When.A<DeskKeysScenario>("refuses a second create for the same handle, naming its level and lane, and replaces it with --replace", (scenario) =>
                {
                    string root = TempRoot();
                    DeskKeyEntry first = Keys(root, "box").Create("client", "test", null, false);
                    string refused = Catch(() => Keys(root, "box").Create("client", "test", null, false));
                    DeskKeyEntry kept = Keys(root, "box").Show("client", "test", null);
                    StringWriter replaceInfo = new StringWriter();
                    DeskKeyEntry replaced = Keys(root, "box", new StringWriter(), replaceInfo).Create("client", "test", null, true);
                    DeskKeyEntry shown = Keys(root, "box").Show("client", "test", null);
                    string folder = Path.Combine(root, "test");
                    string[] asidePems = Directory.GetFiles(folder, "*.replaced-*.pem");
                    string? asideEcc = asidePems.SingleOrDefault(path => Path.GetFileName(path).Contains("-ecc.replaced-", StringComparison.Ordinal));
                    string? asideFingerprint = asideEcc is null ? null : PublicKeyFingerprint.Of(PublicPem(File.ReadAllText(asideEcc)));
                    string[] asideEntries = Directory.GetFiles(folder, "*.replaced-*.entry.json");
                    DeskKeyEntry? asideEntry = asideEntries.Length == 1 ? DeskKeyEntry.FromJson(File.ReadAllText(asideEntries[0])) : null;
                    DeskKeyEntry web = Keys(root, "box").Create("web", "test", replaced.Handle, true);
                    return new ReplaceOutcome(first.Fingerprint, refused, kept.Fingerprint, replaced.Fingerprint, shown.Fingerprint, asidePems.Length, asideFingerprint, asideEntry?.Fingerprint, replaceInfo.ToString(), web.Lane);
                })
                .TheTest
                .ShouldPass<ReplaceOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the second create is refused, naming the level and the lane ({outcome.Refused})", outcome.Refused.Contains("already a test key for the client lane", StringComparison.Ordinal) && outcome.Refused.Contains("--replace", StringComparison.Ordinal));
                    because.ItsTrue("the refused create left the key as it was", outcome.Kept == outcome.First);
                    because.ItsTrue("--replace makes a new key", outcome.Replaced != outcome.First);
                    because.ItsTrue("and show then gives the new one", outcome.ShownAfter == outcome.Replaced);
                    because.ItsTrue($"the refusal says the old key is kept aside and the lane can't sign until the new entry is in ({outcome.Refused})", outcome.Refused.Contains("kept aside", StringComparison.Ordinal) && outcome.Refused.Contains("can't sign at test", StringComparison.Ordinal));
                    because.ItsTrue($"the replaced pair is kept aside ({outcome.AsidePems} files)", outcome.AsidePems == 2);
                    because.ItsTrue("the kept ECC key is the old one", outcome.AsideFingerprint == outcome.First);
                    because.ItsTrue("and so is the kept entry", outcome.AsideEntryFingerprint == outcome.First);
                    because.ItsTrue($"replacing says whose key it was, where the old one went, and that the lane can't sign yet ({outcome.ReplaceInfo})", outcome.ReplaceInfo.Contains("Replacing the test key for the client lane", StringComparison.Ordinal) && outcome.ReplaceInfo.Contains("rename them back", StringComparison.Ordinal) && outcome.ReplaceInfo.Contains("can't sign at test", StringComparison.Ordinal));
                    because.ItsTrue("a replace for another lane gives the handle to that lane", outcome.WebLane == "web");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void KeepKeysForOneLaneOnTwoMachinesUnderTheirOwnHandles()
        {
            When.A<DeskKeysScenario>("gives the same lane on two machines two handles and two keys", (scenario) =>
                {
                    string root = TempRoot();
                    DeskKeyEntry alpha = Keys(root, "Alpha Box.local").Create("web", "dev", null, false);
                    DeskKeyEntry beta = Keys(root, "beta").Create("web", "dev", null, false);
                    DeskKeyEntry alphaShown = Keys(root, "anything").Show(null, "dev", alpha.Handle);
                    DeskKeyEntry betaShown = Keys(root, "anything").Show("web", "dev", beta.Handle);
                    DeskKeyEntry named = Keys(root, "box").Create("web", "dev", "web.laptop-2.dev", false);
                    return new MachinesOutcome(alpha, beta, alphaShown, betaShown, named.Handle);
                })
                .TheTest
                .ShouldPass<MachinesOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a machine name's spaces and dots become '-' ({outcome.Alpha.Handle})", outcome.Alpha.Handle == "web.alpha-box-local.dev");
                    because.ItsTrue($"the other machine has its own handle ({outcome.Beta.Handle})", outcome.Beta.Handle == "web.beta.dev");
                    because.ItsTrue("and its own key", outcome.Alpha.Fingerprint != outcome.Beta.Fingerprint);
                    because.ItsTrue("each is shown by its handle, with its lane", outcome.AlphaShown == outcome.Alpha && outcome.BetaShown == outcome.Beta);
                    because.ItsTrue($"--handle names a key ({outcome.Named})", outcome.Named == "web.laptop-2.dev");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void KeepEachLevelsKeysApart()
        {
            When.A<DeskKeysScenario>("keeps dev and test keys in their own folders, and refuses a level that isn't dev, test or production", (scenario) =>
                {
                    string root = TempRoot();
                    StringWriter devInfo = new StringWriter();
                    StringWriter testInfo = new StringWriter();
                    DeskKeyEntry dev = Keys(root, "box", new StringWriter(), devInfo).Create("client", "dev", null, false);
                    DeskKeyEntry test = Keys(root, "box", new StringWriter(), testInfo).Create("client", "test", null, false);
                    DeskKeyEntry devShown = Keys(root, "box").Show("client", "dev", null);
                    string production = Catch(() => Keys(root, "box").Show("client", "production", null));
                    string prod = Catch(() => Keys(root, "box").Create("client", "prod", null, false));
                    string blank = Catch(() => Keys(root, "box").Create("client", null, null, false));
                    string devAsTest = Catch(() => Keys(root, "box").Show(null, "test", dev.Handle));
                    bool apart = Directory.GetFiles(Path.Combine(root, "dev")).Length == 3 && Directory.GetFiles(Path.Combine(root, "test")).Length == 3;
                    return new LevelsOutcome(dev, test, devShown, production, prod, blank, devAsTest, devInfo.ToString(), testInfo.ToString(), apart);
                })
                .TheTest
                .ShouldPass<LevelsOutcome>((because, outcome) =>
                {
                    because.ItsTrue("dev and test keys differ", outcome.Dev.Fingerprint != outcome.Test.Fingerprint);
                    because.ItsTrue($"each handle ends in its level ({outcome.Dev.Handle}, {outcome.Test.Handle})", outcome.Dev.Handle.EndsWith(".dev", StringComparison.Ordinal) && outcome.Test.Handle.EndsWith(".test", StringComparison.Ordinal));
                    because.ItsTrue("each level's keys are in its own folder", outcome.Apart);
                    because.ItsTrue("show at dev gives the dev key", outcome.DevShown == outcome.Dev);
                    because.ItsTrue($"each command prints the level it's using", outcome.DevInfo.Contains("Level: dev.", StringComparison.Ordinal) && outcome.TestInfo.Contains("Level: test.", StringComparison.Ordinal));
                    because.ItsTrue($"there's no production key to show ({outcome.Production})", outcome.Production.Contains("no key", StringComparison.Ordinal) && outcome.Production.Contains("production", StringComparison.Ordinal));
                    because.ItsTrue($"prod isn't a level ({outcome.Prod})", outcome.Prod.Contains("\"prod\" isn't one", StringComparison.Ordinal));
                    because.ItsTrue($"a level is required ({outcome.Blank})", outcome.Blank.StartsWith("Name the level", StringComparison.Ordinal));
                    because.ItsTrue($"a dev key's handle is refused at test, as ending in another level ({outcome.DevAsTest})", outcome.DevAsTest.Contains("ends in dev, but the level is test", StringComparison.Ordinal));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RefuseABadLaneOrHandleOrTheWrongLane()
        {
            When.A<DeskKeysScenario>("refuses a lane or handle that isn't valid, a show with neither, and a show for another lane's key", (scenario) =>
                {
                    string root = TempRoot();
                    string upper = Catch(() => Keys(root, "box").Create("Client", "dev", null, false));
                    string dotted = Catch(() => Keys(root, "box").Create("client.web", "dev", null, false));
                    string longHandle = Catch(() => Keys(root, new string('m', 70)).Create("client", "dev", null, false));
                    string badHandle = Catch(() => Keys(root, "box").Create("client", "dev", "-client", false));
                    string neither = Catch(() => Keys(root, "box").Show(null, "dev", null));
                    string otherLevel = Catch(() => Keys(root, "box").Create("client", "production", "client.box.dev", false));
                    string ownLevel = Catch(() => Keys(root, "box").Create("client", "production", "client.box.production", false));
                    DeskKeyEntry client = Keys(root, "box").Create("client", "dev", "shared.box.dev", false);
                    string wrongLane = Catch(() => Keys(root, "box").Show("web", "dev", client.Handle));
                    return new RefusalOutcome(upper, dotted, longHandle, badHandle, neither, wrongLane, otherLevel, ownLevel);
                })
                .TheTest
                .ShouldPass<RefusalOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"a lane is lower case ({outcome.Upper})", outcome.Upper.StartsWith("Name the lane", StringComparison.Ordinal));
                    because.ItsTrue($"a lane has no dot, so a handle splits cleanly ({outcome.Dotted})", outcome.Dotted.StartsWith("Name the lane", StringComparison.Ordinal));
                    because.ItsTrue($"a default handle over 64 characters says to pass a shorter one ({outcome.LongHandle})", outcome.LongHandle.Contains("can't be a handle", StringComparison.Ordinal) && outcome.LongHandle.Contains("--handle", StringComparison.Ordinal));
                    because.ItsTrue($"a handle starts with a letter or digit ({outcome.BadHandle})", outcome.BadHandle.Contains("can't be a handle", StringComparison.Ordinal));
                    because.ItsTrue($"show needs a lane or a handle ({outcome.Neither})", outcome.Neither.StartsWith("Name the key", StringComparison.Ordinal));
                    because.ItsTrue($"show refuses another lane's key ({outcome.WrongLane})", outcome.WrongLane.Contains("made for the client lane, not web", StringComparison.Ordinal));
                    because.ItsTrue($"a handle ending in another level is refused ({outcome.OtherLevel})", outcome.OtherLevel.Contains("ends in dev, but the level is production", StringComparison.Ordinal));
                    because.ItsTrue($"a handle ending in its own level is fine ({outcome.OwnLevel})", outcome.OwnLevel == "made client.box.production");
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void RunAsBamDeskKeyCreateAndShow()
        {
            When.A<DeskKeysScenario>("runs bam desk key create and bam desk key show through the CLI's broker, as two words", (scenario) =>
                {
                    string root = TempRoot();
                    string? before = Environment.GetEnvironmentVariable(DeskKeys.RootVariable);
                    Environment.SetEnvironmentVariable(DeskKeys.RootVariable, root);
                    try
                    {
                        ICommandBroker broker = CreateCliBroker();
                        IBrokeredCommandResult created = broker.BrokerCommand(new string[] { "desk", "key", "create", "--lane=client", "--level=dev" });
                        IBrokeredCommandResult shown = broker.BrokerCommand(new string[] { "desk", "key", "show", "--lane=client", "--level=dev" });
                        IBrokeredCommandResult again = broker.BrokerCommand(new string[] { "desk", "key", "create", "--lane=client", "--level=dev" });
                        bool keyMade = Directory.Exists(Path.Combine(root, "dev")) && Directory.GetFiles(Path.Combine(root, "dev"), "*.pem").Length == 2;
                        return new DispatchOutcome(created.Success, shown.Success, again.Success, keyMade);
                    }
                    finally
                    {
                        Environment.SetEnvironmentVariable(DeskKeys.RootVariable, before);
                    }
                })
                .TheTest
                .ShouldPass<DispatchOutcome>((because, outcome) =>
                {
                    because.ItsTrue("bam desk key create runs", outcome.Created);
                    because.ItsTrue("it made the key under BAM_DESK_KEYS", outcome.KeyMade);
                    because.ItsTrue("bam desk key show runs", outcome.Shown);
                    because.ItsTrue("a second create fails", !outcome.Again);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        private static DeskKeys Keys(string root, string machine)
        {
            return Keys(root, machine, new StringWriter(), new StringWriter());
        }

        private static DeskKeys Keys(string root, string machine, TextWriter output, TextWriter info)
        {
            // 2048-bit RSA keeps the tests quick; the desk signs with the ECC key either way.
            return new DeskKeys(root, machine, output, info) { RsaKeyLength = RsaKeyLength._2048 };
        }

        // The public half of a saved key pair's PEM, through bam.encryption, so its fingerprint can be compared.
        private static string PublicPem(string keyPairPem)
        {
            using EccPublicPrivateKeyPair pair = new EccPublicPrivateKeyPair(System.Text.Encoding.UTF8.GetBytes(keyPairPem));
            return pair.PublicKeyPem;
        }

        private static ICommandBroker CreateCliBroker()
        {
            MenuSpecs.LoadList = MenuSpecs.Scan(typeof(DeskMenuContainer).Assembly).ToList();
            ServiceRegistry serviceRegistry = new ServiceRegistry();
            serviceRegistry.CombineWith(BamConsoleContext.Current.ServiceRegistry);
            serviceRegistry.CombineWith(BamCommandContext.Current.ServiceRegistry);
            serviceRegistry
                .For<ICommandArgumentParser>().Use<CommandArgumentParser>()
                .For<IBrokeredCommandArgumentProvider>().Use<SerializedFileBrokeredCommandArgumentProvider>()
                .For<ICommandBroker>().Use<CompositeCommandBroker>();
            return serviceRegistry.Get<ICommandBroker>();
        }

        private static string TempRoot()
        {
            // The folders hold test keys: clear out any an earlier run left behind, then make a fresh one.
            string parent = Path.Combine(Path.GetTempPath(), "bam-desk-key-tests");
            if (Directory.Exists(parent))
            {
                foreach (string stale in Directory.GetDirectories(parent).Where(path => Directory.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddHours(-1)))
                {
                    try
                    {
                        Directory.Delete(stale, true);
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }

            string root = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static string Catch(Func<DeskKeyEntry> action)
        {
            try
            {
                return "made " + action().Handle;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public sealed class DeskKeysScenario
        {
        }

        private sealed record MadeOutcome(DeskKeyEntry Made, DeskKeyEntry Shown, string Fields, string? PrintedFingerprint, string? Recomputed, string Info, bool AnythingPrivate, bool PrivateKept, bool PemHasCarriageReturn);

        private sealed record ReplaceOutcome(string First, string Refused, string Kept, string Replaced, string ShownAfter, int AsidePems, string? AsideFingerprint, string? AsideEntryFingerprint, string ReplaceInfo, string WebLane);

        private sealed record MachinesOutcome(DeskKeyEntry Alpha, DeskKeyEntry Beta, DeskKeyEntry AlphaShown, DeskKeyEntry BetaShown, string Named);

        private sealed record LevelsOutcome(DeskKeyEntry Dev, DeskKeyEntry Test, DeskKeyEntry DevShown, string Production, string Prod, string Blank, string DevAsTest, string DevInfo, string TestInfo, bool Apart);

        private sealed record RefusalOutcome(string Upper, string Dotted, string LongHandle, string BadHandle, string Neither, string WrongLane, string OtherLevel, string OwnLevel);

        private sealed record DispatchOutcome(bool Created, bool Shown, bool Again, bool KeyMade);
    }
}
