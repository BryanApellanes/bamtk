using Bam.Encryption;
using Bam.Protocol.Client.Enrollment;

namespace Bam.Desk
{
    /// <summary>
    /// The console-independent actions behind <c>bam desk key create</c> and <c>bam desk key show</c>: make a lane's
    /// signing key for the owner desk on this machine, for one level, and print its entry for that level's lanes file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The keys are bam.protocol actor keys (<see cref="ActorKeys"/>), kept with <see cref="FileNamedKeyStorage"/> in a
    /// folder per level under <see cref="Root"/>, so keys for different levels are never in the same place. Beside each
    /// key pair is its entry (<see cref="DeskKeyEntry"/>), which holds only public values and records the lane.
    /// </para>
    /// <para>
    /// Nothing here writes a private key anywhere but the key storage: <see cref="Output"/> gets the entry, and
    /// <see cref="Info"/> gets the level, lane, handle and folder.
    /// </para>
    /// </remarks>
    public sealed class DeskKeys
    {
        /// <summary>The environment variable that moves the key folder from <see cref="DefaultRoot"/>.</summary>
        public const string RootVariable = "BAM_DESK_KEYS";

        private const string EntrySuffix = ".entry.json";

        /// <summary>Makes the command.</summary>
        /// <param name="root">The folder that holds a folder of keys for each level.</param>
        /// <param name="machine">This machine's name, as it goes into a default handle.</param>
        /// <param name="output">Where the entry is written: stdout, so it can be redirected into a file.</param>
        /// <param name="info">Where the lines for the person are written: stderr.</param>
        public DeskKeys(string root, string machine, TextWriter output, TextWriter info)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            ArgumentNullException.ThrowIfNull(machine);
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(info);
            Root = Path.GetFullPath(root);
            Machine = machine;
            Output = output;
            Info = info;
        }

        /// <summary>The key folder bam uses: <see cref="RootVariable"/> when it's set, otherwise <c>~/.bam/desk/keys</c>.</summary>
        public static string DefaultRoot
        {
            get
            {
                string? configured = Environment.GetEnvironmentVariable(RootVariable);
                return string.IsNullOrWhiteSpace(configured) ? Path.Combine(BamProfile.Path, "desk", "keys") : configured;
            }
        }

        /// <summary>The folder that holds a folder of keys for each level.</summary>
        public string Root { get; }

        /// <summary>This machine's name, as given.</summary>
        public string Machine { get; }

        /// <summary>Where the entry is written.</summary>
        public TextWriter Output { get; }

        /// <summary>Where the lines for the person are written.</summary>
        public TextWriter Info { get; }

        /// <summary>The RSA key length for new keys. The desk signs with the ECC key; the RSA key is the actor's other half.</summary>
        public RsaKeyLength RsaKeyLength { get; init; } = RsaKeyLength._4096;

        /// <summary>
        /// Makes a key pair for a lane at a level, keeps it on this machine and writes its entry. It refuses to replace a
        /// key the handle already has unless <paramref name="replace"/> is true. A replaced key pair, and its entry, are
        /// kept aside under the same names with <c>.replaced-&lt;UTC time&gt;</c> added, so a mistaken replace can be undone
        /// by renaming them back. Until the level's lanes file has the new entry, the lane can't sign at that level.
        /// </summary>
        /// <param name="lane">The lane, such as <c>client</c>.</param>
        /// <param name="level">The level: <c>dev</c>, <c>test</c> or <c>production</c>.</param>
        /// <param name="handle">The handle, or null for <see cref="DefaultHandle"/>.</param>
        /// <param name="replace">Whether to replace a key the handle already has.</param>
        /// <returns>The entry.</returns>
        /// <exception cref="ArgumentException">The lane, level or handle isn't valid.</exception>
        /// <exception cref="InvalidOperationException">The handle already has a key and <paramref name="replace"/> is false.</exception>
        public DeskKeyEntry Create(string? lane, string? level, string? handle, bool replace)
        {
            string checkedLevel = DeskLevel.Parse(level);
            string checkedLane = Lane(lane);
            string checkedHandle = Handle(handle, checkedLane, checkedLevel);
            Info.WriteLine($"Level: {checkedLevel}. Lane: {checkedLane}. Handle: {checkedHandle}.");

            FileNamedKeyStorage storage = Storage(checkedLevel);
            bool hasKey = HasAnyKey(storage, checkedHandle);
            DeskKeyEntry? existing = hasKey ? ReadEntry(checkedLevel, checkedHandle) : null;
            string owner = existing is null ? string.Empty : $" for the {existing.Lane} lane";
            if (hasKey && !replace)
            {
                throw new InvalidOperationException($"There's already a {checkedLevel} key{owner} under the handle {checkedHandle} in {storage.RootPath}. Pass --replace to make a new one. The old key is kept aside, and the lane can't sign at {checkedLevel} until the {checkedLevel} lanes file has the new entry.");
            }

            if (hasKey)
            {
                string kept = KeepAside(storage, checkedLevel, checkedHandle);
                Info.WriteLine($"Replacing the {checkedLevel} key{owner} under {checkedHandle}. The old key and entry are kept in {storage.RootPath} with {kept} added to their names; rename them back to undo. The {checkedLane} lane can't sign at {checkedLevel} until the {checkedLevel} lanes file has the new entry.");
            }

            DeskKeyEntry entry;
            using (ActorKeys keys = ActorKeys.Generate(RsaKeyLength))
            {
                keys.Save(storage, checkedHandle);
                entry = new DeskKeyEntry(checkedLane, checkedHandle, checkedLevel, Pem(keys.PublicEccKeyPem), keys.EccFingerprint);
            }

            File.WriteAllText(EntryPath(checkedLevel, checkedHandle), entry.ToJson());
            Info.WriteLine($"{(hasKey ? "Made a new" : "Made a")} {checkedLevel} key for the {checkedLane} lane. Its private half stays in {storage.RootPath}.");
            Info.WriteLine($"Add the entry below to the {checkedLevel} lanes file's keys. Its fingerprint is {entry.Fingerprint}.");
            Output.WriteLine(entry.ToJson());
            return entry;
        }

        /// <summary>
        /// Writes the entry of a key made earlier, read from the key itself, so it can be compared with a lanes file
        /// before it's added. The public key and fingerprint come from the saved key, never from the saved entry.
        /// </summary>
        /// <param name="lane">The lane, or null when <paramref name="handle"/> is given.</param>
        /// <param name="level">The level.</param>
        /// <param name="handle">The handle, or null for <see cref="DefaultHandle"/>.</param>
        /// <returns>The entry.</returns>
        /// <exception cref="ArgumentException">The level, lane or handle isn't valid, or neither a lane nor a handle is given.</exception>
        /// <exception cref="InvalidOperationException">There's no key under the handle, or it was made for another lane.</exception>
        public DeskKeyEntry Show(string? lane, string? level, string? handle)
        {
            string checkedLevel = DeskLevel.Parse(level);
            string? checkedLane = lane is null ? null : Lane(lane);
            if (checkedLane is null && handle is null)
            {
                throw new ArgumentException("Name the key: --lane=<lane>, or --handle=<handle>.");
            }

            string checkedHandle = handle is null ? Handle(null, checkedLane!, checkedLevel) : Handle(handle, checkedLane ?? "lane", checkedLevel);
            Info.WriteLine($"Level: {checkedLevel}. Handle: {checkedHandle}.");
            FileNamedKeyStorage storage = Storage(checkedLevel);
            DeskKeyEntry? saved = ReadEntry(checkedLevel, checkedHandle);
            using (ActorKeys? keys = ActorKeys.Load(storage, checkedHandle))
            {
                if (keys is null || saved is null)
                {
                    string what = keys is null ? "no key" : "a key but no entry naming its lane";
                    throw new InvalidOperationException($"There's {what} for the handle {checkedHandle} at the {checkedLevel} level in {storage.RootPath}. Make one with bam desk key create --lane=<lane> --level={checkedLevel}.");
                }

                if (checkedLane is not null && !string.Equals(saved.Lane, checkedLane, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"The {checkedLevel} key under the handle {checkedHandle} was made for the {saved.Lane} lane, not {checkedLane}.");
                }

                DeskKeyEntry entry = new DeskKeyEntry(saved.Lane, checkedHandle, checkedLevel, Pem(keys.PublicEccKeyPem), keys.EccFingerprint);
                Info.WriteLine($"Lane: {entry.Lane}. Fingerprint: {entry.Fingerprint}.");
                Output.WriteLine(entry.ToJson());
                return entry;
            }
        }

        /// <summary>
        /// Opens a key made earlier, to sign requests to the desk with it (bamtk#450). The lane comes from the key's saved
        /// entry; given <paramref name="lane"/>, a key made for another lane is refused. Nothing is printed.
        /// </summary>
        /// <param name="lane">The lane, or null when <paramref name="handle"/> is given.</param>
        /// <param name="level">The level.</param>
        /// <param name="handle">The handle, or null for <see cref="DefaultHandle"/>.</param>
        /// <returns>The signer; the caller disposes it.</returns>
        /// <exception cref="ArgumentException">The level, lane or handle isn't valid, or neither a lane nor a handle is given.</exception>
        /// <exception cref="InvalidOperationException">There's no key under the handle, or it was made for another lane.</exception>
        public DeskSigner Open(string? lane, string? level, string? handle)
        {
            string checkedLevel = DeskLevel.Parse(level);
            string? checkedLane = lane is null ? null : Lane(lane);
            if (checkedLane is null && handle is null)
            {
                throw new ArgumentException("Name the lane's key: --lane=<lane>, or --handle=<handle>.");
            }

            string checkedHandle = handle is null ? Handle(null, checkedLane!, checkedLevel) : Handle(handle, checkedLane ?? "lane", checkedLevel);
            FileNamedKeyStorage storage = Storage(checkedLevel);
            DeskKeyEntry? saved = ReadEntry(checkedLevel, checkedHandle);
            ActorKeys? keys = ActorKeys.Load(storage, checkedHandle);
            if (keys is null || saved is null)
            {
                keys?.Dispose();
                string what = keys is null ? "no key" : "a key but no entry naming its lane";
                throw new InvalidOperationException($"There's {what} for the handle {checkedHandle} at the {checkedLevel} level in {storage.RootPath}. Make one with bam desk key create --lane=<lane> --level={checkedLevel}, and have its entry added to the {checkedLevel} lanes file.");
            }

            if (checkedLane is not null && !string.Equals(saved.Lane, checkedLane, StringComparison.Ordinal))
            {
                keys.Dispose();
                throw new InvalidOperationException($"The {checkedLevel} key under the handle {checkedHandle} was made for the {saved.Lane} lane, not {checkedLane}.");
            }

            return new DeskSigner(saved.Lane, checkedHandle, checkedLevel, keys);
        }

        /// <summary>
        /// The handle a key gets when none is given: <c>&lt;lane&gt;.&lt;machine&gt;.&lt;level&gt;</c>, such as
        /// <c>client.vivobook.dev</c>. The machine name is lower-cased, and any character other than a letter, digit,
        /// <c>_</c> or <c>-</c> becomes <c>-</c>, so a handle always splits into three parts at its dots.
        /// </summary>
        /// <param name="lane">The lane.</param>
        /// <param name="level">The level.</param>
        /// <returns>The handle.</returns>
        public string DefaultHandle(string lane, string level)
        {
            string machine = new string(Machine.Trim().ToLowerInvariant()
                .Select(character => char.IsAsciiLetterOrDigit(character) || character == '_' || character == '-' ? character : '-')
                .ToArray()).Trim('-');
            return $"{lane}.{(machine.Length == 0 ? "machine" : machine)}.{level}";
        }

        private string Handle(string? handle, string lane, string level)
        {
            string chosen = handle?.Trim() ?? DefaultHandle(lane, level);
            if (!ActorKeys.IsValidHandle(chosen))
            {
                string why = handle is null ? " Pass a shorter one with --handle." : string.Empty;
                throw new ArgumentException($"\"{DeskLevel.Printable(chosen)}\" can't be a handle: a handle is 1 to 64 ASCII letters, digits, '.', '_' or '-', starting with a letter or digit.{why}");
            }

            // A handle that ends in another level's name would read as that level in a lanes file.
            string last = chosen.Substring(chosen.LastIndexOf('.') + 1);
            if (DeskLevel.All.Contains(last, StringComparer.Ordinal) && !string.Equals(last, level, StringComparison.Ordinal))
            {
                throw new ArgumentException($"The handle {chosen} ends in {last}, but the level is {level}. End it in .{level}, or leave --handle out.");
            }

            return chosen;
        }

        // Copies the handle's key pair and entry to names ending .replaced-<UTC time>, through the same storage, so the
        // copies get the same file modes. Returns the suffix.
        private string KeepAside(FileNamedKeyStorage storage, string level, string handle)
        {
            string suffix = ".replaced-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", System.Globalization.CultureInfo.InvariantCulture);
            foreach (string name in new[] { ActorKeys.RsaKeyName(handle), ActorKeys.EccKeyName(handle) })
            {
                byte[]? bytes = storage.GetNamedKey(name);
                if (bytes is { Length: > 0 })
                {
                    try
                    {
                        storage.SaveNamedKey(name + suffix, bytes);
                    }
                    finally
                    {
                        Array.Clear(bytes);
                    }
                }
            }

            string entry = EntryPath(level, handle);
            if (File.Exists(entry))
            {
                File.Copy(entry, Path.Combine(Root, level, ActorKeys.EccKeyName(handle) + suffix + EntrySuffix), false);
            }

            return suffix;
        }

        private static string Lane(string? lane)
        {
            string chosen = lane?.Trim() ?? string.Empty;
            bool valid = chosen.Length > 0 && chosen.Length <= 32 && char.IsAsciiLetterLower(chosen[0])
                && chosen.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-');
            if (!valid)
            {
                throw new ArgumentException($"Name the lane with --lane, such as --lane=client: up to 32 lower-case letters, digits or '-', starting with a letter (\"{DeskLevel.Printable(chosen)}\" isn't one).");
            }

            return chosen;
        }

        // The same entry on every platform: a PEM's line breaks are written as \n. The fingerprint doesn't depend on them.
        private static string Pem(string pem)
        {
            return pem.Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        private FileNamedKeyStorage Storage(string level)
        {
            return new FileNamedKeyStorage(Path.Combine(Root, level));
        }

        private static bool HasAnyKey(FileNamedKeyStorage storage, string handle)
        {
            byte[]? rsa = storage.GetNamedKey(ActorKeys.RsaKeyName(handle));
            byte[]? ecc = storage.GetNamedKey(ActorKeys.EccKeyName(handle));
            bool any = (rsa is { Length: > 0 }) || (ecc is { Length: > 0 });
            if (rsa != null)
            {
                Array.Clear(rsa);
            }

            if (ecc != null)
            {
                Array.Clear(ecc);
            }

            return any;
        }

        private string EntryPath(string level, string handle)
        {
            return Path.Combine(Root, level, ActorKeys.EccKeyName(handle) + EntrySuffix);
        }

        private DeskKeyEntry? ReadEntry(string level, string handle)
        {
            string path = EntryPath(level, handle);
            return File.Exists(path) ? DeskKeyEntry.FromJson(File.ReadAllText(path)) : null;
        }
    }
}
