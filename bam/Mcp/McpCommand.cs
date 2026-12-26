using System.Text.Json.Nodes;
using Bam.Protocol;
using Bam.Protocol.Client.Mcp;
using Bam.Protocol.Client.Oauth;

namespace Bam.Mcp
{
    /// <summary>
    /// The console-independent actions behind <c>bam mcp</c>: sign in to an MCP server that wants DPoP-bound tokens
    /// (bambot's <c>/mcp</c>), list its tools, call one, and sign out.  The menu (<see cref="McpMenuContainer"/>) is a thin
    /// wrapper; everything here takes its network, browser, clock and storage as arguments so it can be tested without a
    /// console.  Failures throw <see cref="OauthClientException"/> or <see cref="McpClientException"/> with a message
    /// meant for the person; no message, and nothing written to <see cref="Output"/>, carries a token or a key.
    /// </summary>
    public sealed class McpCommand
    {
        /// <summary>The name the client registers under, shown on the sign-in page.</summary>
        public const string ClientName = "bam CLI";

        /// <summary>The scopes asked for when none are given.</summary>
        public const string DefaultScope = "mcp:read";

        /// <summary>The scopes the client registers for, so a later sign-in can ask for more without registering again.</summary>
        public static readonly IReadOnlyList<string> RegisteredScopes = new[] { "mcp:read", "mcp:execute", "mcp:write", "offline_access" };

        private readonly HttpMessageHandler _network;
        private readonly IBrowserLauncher _browser;
        private readonly TimeProvider _clock;
        private readonly McpCredentialStore _store;

        /// <summary>Makes the command.</summary>
        /// <param name="network">Sends the HTTP requests.</param>
        /// <param name="browser">Opens the sign-in page.</param>
        /// <param name="clock">Stamps proofs and checks expiries.</param>
        /// <param name="store">Keeps the client id, key and refresh token.</param>
        /// <param name="output">Where progress lines are written.</param>
        public McpCommand(HttpMessageHandler network, IBrowserLauncher browser, TimeProvider clock, McpCredentialStore store, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(network);
            ArgumentNullException.ThrowIfNull(browser);
            ArgumentNullException.ThrowIfNull(clock);
            ArgumentNullException.ThrowIfNull(store);
            ArgumentNullException.ThrowIfNull(output);
            _network = network;
            _browser = browser;
            _clock = clock;
            _store = store;
            Output = output;
        }

        /// <summary>Where progress lines are written.</summary>
        public TextWriter Output { get; }

        /// <summary>How long a command waits for another <c>bam mcp</c> command using the same server's sign-in.</summary>
        public TimeSpan LockTimeout { get; init; } = TimeSpan.FromMinutes(2);

        /// <summary>How long a sign-in waits for the browser.</summary>
        public TimeSpan SignInTimeout { get; init; } = LoopbackSignIn.DefaultTimeout;

        /// <summary>
        /// Signs in: discovers the server's authorization server, registers once (keeping the client id and a new DPoP
        /// key), sends the person's browser to sign in, and keeps the refresh token.  The server becomes the default.
        /// </summary>
        /// <param name="server">The server's MCP endpoint, such as <c>https://dev.bambot.net/mcp</c>.</param>
        /// <param name="scope">The scopes to ask for, space-separated; <see cref="DefaultScope"/> when null or blank.</param>
        /// <param name="cancellationToken">Cancels the sign-in.</param>
        /// <returns>The scopes granted.</returns>
        public async Task<string> LoginAsync(Uri server, string? scope, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(server);
            using IDisposable held = await _store.LockAsync(server, LockTimeout, cancellationToken).ConfigureAwait(false);
            HttpClient http = OauthClient();
            OauthServerProfile profile = await new OauthDiscovery(http).DiscoverAsync(server, cancellationToken).ConfigureAwait(false);
            Output.WriteLine($"{server} signs in with {profile.Server.Issuer}.");

            List<string> scopes = (string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (!scopes.Contains("offline_access", StringComparer.Ordinal))
            {
                scopes.Add("offline_access");
            }

            McpCredentials? saved = _store.Read(server);
            using (LoopbackRedirect redirect = LoopbackRedirect.Start())
            {
                string clientId;
                DpopProofSigner key;
                if (saved is null)
                {
                    PublicClientRegistration registration = await new PublicClientRegistrar(http)
                        .RegisterAsync(profile, ClientName, redirect.Uri, RegisteredScopes, cancellationToken).ConfigureAwait(false);
                    clientId = registration.ClientId!;
                    key = DpopProofSigner.Create();
                    _store.SaveClient(server, clientId, key);
                    Output.WriteLine($"Registered with {profile.Server.Issuer}.");
                }
                else
                {
                    clientId = saved.ClientId;
                    key = saved.Key;
                }

                using (key)
                {
                    Output.WriteLine("Opening your browser to sign in. Waiting for it to come back...");
                    LoopbackSignIn loopback = new LoopbackSignIn(_browser)
                    {
                        ShowAuthorizationUri = uri => Output.WriteLine($"If no browser opens, go to: {uri.AbsoluteUri}")
                    };
                    LoopbackSignInResult signIn = await loopback
                        .SignInAsync(redirect, profile, clientId, scopes, key, SignInTimeout, cancellationToken).ConfigureAwait(false);
                    OauthTokens tokens = await new DpopTokenClient(http, profile, clientId, key, _clock)
                        .RedeemAsync(signIn.Code, signIn.Verifier, signIn.RedirectUri, cancellationToken).ConfigureAwait(false);
                    _store.SaveTokens(server, tokens.RefreshToken, tokens.Scope);
                    _store.SetDefaultServer(server);
                    Output.WriteLine($"Signed in to {server} with {(tokens.Scope.Length == 0 ? "no scopes named" : tokens.Scope)}.");
                    return tokens.Scope;
                }
            }
        }

        /// <summary>Lists the server's tools.</summary>
        /// <param name="server">The server, or null for the default.</param>
        /// <param name="cancellationToken">Cancels the calls.</param>
        /// <returns>The tools.</returns>
        public async Task<IReadOnlyList<McpTool>> ToolsAsync(Uri? server, CancellationToken cancellationToken = default)
        {
            return await WithClientAsync(server, (mcp, token) => mcp.ListToolsAsync(token), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Calls one of the server's tools.</summary>
        /// <param name="server">The server, or null for the default.</param>
        /// <param name="tool">The tool's name.</param>
        /// <param name="arguments">The arguments, each <c>name=value</c>.</param>
        /// <param name="cancellationToken">Cancels the call.</param>
        /// <returns>What the tool answered.</returns>
        public async Task<McpToolResult> CallAsync(Uri? server, string tool, IEnumerable<string> arguments, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tool);
            JsonObject parsed = McpHttpClient.ParseArguments(arguments);
            // This client declares no elicitation capability, so a server won't send an approval link; say why a call may wait.
            Output.WriteLine($"Calling {ServerText.Printable(tool)}. A tool that needs approval waits until it's approved on the server, or the server gives up.");
            return await WithClientAsync(server, (mcp, token) => mcp.CallToolAsync(tool, parsed, token), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Signs out of a server: forgets its client id, key and refresh token.</summary>
        /// <param name="server">The server, or null for the default.</param>
        /// <returns>Whether there was anything to forget.</returns>
        public bool Logout(Uri? server)
        {
            Uri target = server ?? _store.DefaultServer() ?? throw new OauthClientException("There's no server to sign out of. Name one with --server.");
            using (_store.LockAsync(target, LockTimeout, CancellationToken.None).GetAwaiter().GetResult())
            {
                return _store.Forget(target);
            }
        }

        /// <summary>Reads a <c>--server</c> value: null when it was left out, otherwise an absolute https URL (http on loopback only); a blank value is refused.</summary>
        /// <param name="value">The value.</param>
        /// <returns>The server, or null when <paramref name="value"/> is null.</returns>
        /// <exception cref="OauthClientException">The value is blank or isn't such a URL.</exception>
        public static Uri? ParseServer(string? value)
        {
            if (value is null)
            {
                return null;
            }

            // A blank --server= is a mistake, not a request for the default server.
            if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? server)
                || !(server.Scheme == Uri.UriSchemeHttps || (server.Scheme == Uri.UriSchemeHttp && server.IsLoopback))
                || !string.IsNullOrEmpty(server.UserInfo) || !string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment))
            {
                throw new OauthClientException($"\"{ServerText.Printable(value)}\" isn't an https URL of an MCP endpoint, such as https://dev.bambot.net/mcp.");
            }

            return server;
        }

        /// <summary>
        /// A tool's text made safe for a terminal: line breaks and tabs are kept, every other control character
        /// (escape sequences, bells) and the bidirectional overrides are removed.
        /// </summary>
        /// <param name="text">The tool's text.</param>
        /// <returns>The printable text.</returns>
        public static string PrintableToolText(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            return string.Join("\n", text.Replace("\r\n", "\n").Split('\n').Select(line => string.Join("\t", line.Split('\t').Select(UnboundedPrintable))));
        }

        private static string UnboundedPrintable(string text)
        {
            return new string(text.Where(ServerText.IsPrintable).ToArray());
        }

        /// <summary>Splits a <c>--args</c> value into <c>name=value</c> arguments on <c>;</c>.</summary>
        /// <param name="value">The value, or null.</param>
        /// <returns>The arguments.</returns>
        public static IReadOnlyList<string> SplitArguments(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? Array.Empty<string>() : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        private HttpClient OauthClient() => new HttpClient(_network, false) { Timeout = TimeSpan.FromSeconds(30) };

        private async Task<TResult> WithClientAsync<TResult>(Uri? server, Func<McpHttpClient, CancellationToken, Task<TResult>> act, CancellationToken cancellationToken)
        {
            Uri target = server ?? _store.DefaultServer() ?? throw new OauthClientException("There's no server yet. Sign in first: bam mcp login --server=https://dev.bambot.net/mcp");
            // One command at a time per server: two refreshing the same stored refresh token would look like reuse to
            // the authorization server, which then ends the whole sign-in.
            using IDisposable held = await _store.LockAsync(target, LockTimeout, cancellationToken).ConfigureAwait(false);
            McpCredentials saved = _store.Read(target) ?? throw new OauthClientException($"You aren't signed in to {target}. Run: bam mcp login --server={target}");
            using (saved.Key)
            {
                if (saved.RefreshToken is null)
                {
                    throw new OauthClientException($"You aren't signed in to {target}. Run: bam mcp login --server={target}");
                }

                HttpClient http = OauthClient();
                OauthServerProfile profile = await new OauthDiscovery(http).DiscoverAsync(target, cancellationToken).ConfigureAwait(false);
                DpopTokenClient tokens = new DpopTokenClient(http, profile, saved.ClientId, saved.Key, _clock);
                OauthTokens current;
                try
                {
                    current = await tokens.RefreshAsync(saved.RefreshToken, cancellationToken).ConfigureAwait(false);
                }
                catch (OauthClientException ex) when (ex.Error == "invalid_grant")
                {
                    _store.SaveTokens(target, null, saved.Scope);
                    throw new OauthClientException($"Your sign-in to {target} has ended. Run: bam mcp login --server={target}", ex.Status, ex.Error);
                }

                _store.SaveTokens(target, current.RefreshToken, current.Scope);
                DpopTokenSession session = new DpopTokenSession(tokens, current, saved.Key, _clock);
                session.TokensChanged += (sender, args) => _store.SaveTokens(target, args.Tokens.RefreshToken, args.Tokens.Scope);
                // The MCP client keeps its own time limits (a tool call may run for minutes), and closes its session when done.
                HttpClient mcpHttp = new HttpClient(new DpopHttpHandler(session, _network), false) { Timeout = Timeout.InfiniteTimeSpan };
                await using (McpHttpClient mcp = new McpHttpClient(mcpHttp, target, typeof(McpCommand).Assembly.GetName().Version?.ToString() ?? "1.0.0"))
                {
                    return await act(mcp, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
