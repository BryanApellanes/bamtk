using System.Security.Cryptography;
using System.Text;
using Bam.Encryption;
using Bam.Protocol;

namespace Bam.Mcp
{
    /// <summary>
    /// Keeps what <c>bam mcp</c> needs between runs, per server: the client id whoiam.is registered, the DPoP key the
    /// tokens are bound to, and the refresh token.  It uses <see cref="FileNamedKeyStorage"/>, so on Unix the folder is
    /// mode 0700 and each file 0600; on Windows the folder sits under the user's profile.  The access token is never
    /// stored: each run refreshes.
    /// </summary>
    public sealed class McpCredentialStore
    {
        private const string ClientIdName = "client-id";
        private const string KeyName = "dpop-key";
        private const string RefreshTokenName = "refresh-token";
        private const string ScopeName = "scope";
        private const string DefaultServerName = "default-server";
        private const string IssuerName = "issuer";
        private const string ServerName = "server";
        private const string PreRegisteredName = "pre-registered";

        private readonly string _root;

        /// <summary>Makes the store.</summary>
        /// <param name="root">The folder holding one sub-folder per server, normally <c>~/.bam/mcp</c>.</param>
        public McpCredentialStore(string root)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            _root = root;
        }

        /// <summary>The default folder: <c>mcp</c> under the bam profile.</summary>
        public static string DefaultRoot => Path.Combine(BamProfile.Path, "mcp");

        /// <summary>
        /// The folder a server's credentials are kept in: its host, port and path with anything but letters, digits, dots
        /// and hyphens made <c>_</c> (so <c>[::1]</c> is a valid name on Windows), then a hash of the exact URL, so two
        /// servers whose names read alike never share a folder.
        /// </summary>
        /// <param name="server">The server's MCP endpoint.</param>
        /// <returns>The folder.</returns>
        public string FolderFor(Uri server)
        {
            ArgumentNullException.ThrowIfNull(server);
            string readable = server.IdnHost + (server.IsDefaultPort ? string.Empty : "_" + server.Port) + server.AbsolutePath.TrimEnd('/');
            string safe = new string(readable.Select(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-' ? c : '_').ToArray());
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(server.AbsoluteUri))).Substring(0, 8).ToLowerInvariant();
            return Path.Combine(_root, safe + "-" + hash);
        }

        /// <summary>Reads a server's saved credentials, or null when it has none (or they can't be read).</summary>
        /// <param name="server">The server's MCP endpoint.</param>
        /// <returns>The credentials.</returns>
        public McpCredentials? Read(Uri server)
        {
            string folder = FolderFor(server);
            if (!Directory.Exists(folder))
            {
                return null;
            }

            FileNamedKeyStorage storage = new FileNamedKeyStorage(folder);
            string? clientId = Text(storage, ClientIdName);
            DpopProofSigner? key = DpopProofSigner.FromPkcs8(Text(storage, KeyName));
            if (clientId is null || key is null)
            {
                key?.Dispose();
                return null;
            }

            return new McpCredentials(clientId, key, Text(storage, RefreshTokenName), Text(storage, ScopeName) ?? string.Empty, Text(storage, IssuerName), Text(storage, ServerName), Text(storage, PreRegisteredName) == "true");
        }

        /// <summary>
        /// Saves a server's client id and key, with the issuer that knows the client and the exact server URL, so a later
        /// command can tell when either has changed.  Anything saved for the server before is forgotten first.
        /// </summary>
        /// <param name="server">The server's MCP endpoint.</param>
        /// <param name="clientId">The client id.</param>
        /// <param name="key">The DPoP key.</param>
        /// <param name="issuer">The authorization server's issuer.</param>
        /// <param name="preRegistered">Whether the client id was given (<c>--clientId</c>) rather than registered by bam.</param>
        public void SaveClient(Uri server, string clientId, DpopProofSigner key, string issuer, bool preRegistered = false)
        {
            ArgumentNullException.ThrowIfNull(server);
            ArgumentNullException.ThrowIfNull(key);
            ArgumentException.ThrowIfNullOrWhiteSpace(issuer);
            string folder = FolderFor(server);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }

            FileNamedKeyStorage storage = new FileNamedKeyStorage(folder);
            Save(storage, ClientIdName, clientId);
            Save(storage, KeyName, key.ToPkcs8());
            Save(storage, IssuerName, issuer);
            Save(storage, ServerName, server.AbsoluteUri);
            Save(storage, PreRegisteredName, preRegistered ? "true" : "false");
        }

        /// <summary>Saves a server's refresh token and granted scopes; an empty refresh token is saved as none.</summary>
        /// <param name="server">The server's MCP endpoint.</param>
        /// <param name="refreshToken">The refresh token, or null.</param>
        /// <param name="scope">The scopes granted.</param>
        public void SaveTokens(Uri server, string? refreshToken, string scope)
        {
            FileNamedKeyStorage storage = new FileNamedKeyStorage(FolderFor(server));
            Save(storage, RefreshTokenName, refreshToken ?? string.Empty);
            Save(storage, ScopeName, scope);
        }

        /// <summary>Forgets a server: deletes its folder.</summary>
        /// <param name="server">The server's MCP endpoint.</param>
        /// <returns>Whether there was anything to forget.</returns>
        public bool Forget(Uri server)
        {
            string folder = FolderFor(server);
            if (!Directory.Exists(folder))
            {
                return false;
            }

            Directory.Delete(folder, true);
            if (string.Equals(DefaultServer()?.ToString(), server.ToString(), StringComparison.Ordinal))
            {
                File.Delete(Path.Combine(_root, DefaultServerName));
            }

            return true;
        }

        /// <summary>
        /// Takes the server's lock, held across processes: a file opened for exclusive use in the store's folder.  Two
        /// <c>bam mcp</c> commands for one server run one after the other, so they never refresh the same refresh token.
        /// </summary>
        /// <param name="server">The server's MCP endpoint.</param>
        /// <param name="timeout">How long to wait for another command to finish.</param>
        /// <param name="cancellationToken">Stops waiting.</param>
        /// <returns>The lock; dispose it to let go.</returns>
        /// <exception cref="Bam.Protocol.Client.Oauth.OauthClientException">Another command held it for longer than <paramref name="timeout"/>.</exception>
        public async Task<IDisposable> LockAsync(Uri server, TimeSpan timeout, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(server);
            Directory.CreateDirectory(_root);
            string path = Path.Combine(_root, Path.GetFileName(FolderFor(server)) + ".lock");
            DateTimeOffset giveUp = DateTimeOffset.UtcNow + timeout;
            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                }
                // On Windows, opening the file while its last holder is deleting it is refused as access denied; that's a wait
                // too.  Access denied with no lock file there is a folder bam can't write to, and waiting won't help.
                catch (UnauthorizedAccessException ex) when (!File.Exists(path))
                {
                    throw new Bam.Protocol.Client.Oauth.OauthClientException($"bam can't write to {_root}, where it keeps MCP sign-ins.", ex);
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && DateTimeOffset.UtcNow < giveUp)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new Bam.Protocol.Client.Oauth.OauthClientException($"Another bam mcp command is still using the sign-in to {server}. Try again when it finishes.", ex);
                }
            }
        }

        /// <summary>The server the last sign-in was to, or null.</summary>
        /// <returns>The server.</returns>
        public Uri? DefaultServer()
        {
            string path = Path.Combine(_root, DefaultServerName);
            return File.Exists(path) && Uri.TryCreate(File.ReadAllText(path).Trim(), UriKind.Absolute, out Uri? server) ? server : null;
        }

        /// <summary>Remembers the server the last sign-in was to.</summary>
        /// <param name="server">The server.</param>
        public void SetDefaultServer(Uri server)
        {
            ArgumentNullException.ThrowIfNull(server);
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, DefaultServerName), server.ToString());
        }

        private static string? Text(FileNamedKeyStorage storage, string name)
        {
            byte[]? bytes = storage.GetNamedKey(name);
            if (bytes is null || bytes.Length == 0)
            {
                return null;
            }

            return Encoding.UTF8.GetString(bytes);
        }

        private static void Save(FileNamedKeyStorage storage, string name, string value)
        {
            if (!storage.SaveNamedKey(name, Encoding.UTF8.GetBytes(value)))
            {
                throw new IOException($"Couldn't save {name} for the MCP server.");
            }
        }
    }

    /// <summary>A server's saved credentials.  The key and the refresh token are secrets.</summary>
    /// <param name="ClientId">The client id.</param>
    /// <param name="Key">The DPoP key.</param>
    /// <param name="RefreshToken">The refresh token, or null when signed out.</param>
    /// <param name="Scope">The scopes last granted.</param>
    /// <param name="Issuer">The issuer that knows the client, or null when it wasn't recorded.</param>
    /// <param name="Server">The exact server URL the client was saved for, or null when it wasn't recorded.</param>
    /// <param name="PreRegistered">Whether the client id was given with <c>--clientId</c> rather than registered by bam.</param>
    public sealed record McpCredentials(string ClientId, DpopProofSigner Key, string? RefreshToken, string Scope, string? Issuer, string? Server, bool PreRegistered)
    {
        /// <summary>A description safe to show.</summary>
        /// <returns>The description.</returns>
        public override string ToString() => $"McpCredentials {{ ClientId = {ClientId}, Scope = {Scope}, RefreshToken = {(RefreshToken is null ? "none" : "held")} }}";
    }
}
