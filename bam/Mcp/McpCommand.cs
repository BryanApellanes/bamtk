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
        /// How long one tool-call request may take, in minutes: the <see cref="McpHttpClient.ToolCallTimeout"/> bam uses.  It
        /// stays above bambot's longest hold of one round (55 seconds) and above its 5-minute approval time, for which an
        /// older (2025-11-25) client's request is held.
        /// </summary>
        internal const int ToolCallMinutes = 6;

        /// <summary>Waits between the rounds of a call that waits for an approval; tests replace it.</summary>
        public Func<TimeSpan, CancellationToken, Task>? RoundDelay { get; init; }

        /// <summary>The most requests a call waiting for an approval may take.</summary>
        public int MaxApprovalRounds { get; init; } = McpToolCallRunner.DefaultMaxRounds;

        /// <summary>How long a call may wait for an approval: past the server's own 5 minutes, so the server ends it first.</summary>
        public TimeSpan MaxApprovalWait { get; init; } = TimeSpan.FromMinutes(6);

        /// <summary>Whether to ask for MCP 2026-07-28 first; false asks for 2025-11-25 only.  Tests use it to play an older client.</summary>
        public bool PreferLatestProtocol { get; init; } = true;

        /// <summary>
        /// Signs in: discovers the server's authorization server, registers once (keeping the client id and a new DPoP
        /// key) unless a pre-registered client id is given, sends the person's browser to sign in, and keeps the refresh
        /// token.  The server becomes the default.  A saved client is reused only for the same issuer and exact server
        /// URL; otherwise the client is registered afresh with a new key.  If a sign-in with a reused client that bam
        /// registered fails with no answer from the server (or <c>invalid_client</c> or <c>unauthorized_client</c>), the saved
        /// refresh token is tried: the client is forgotten, so the next sign-in registers again, only when the authorization server says it doesn't know
        /// it or there is no refresh token to try.  A refused sign-in (such as Deny) keeps it.  A client given with
        /// <c>--clientId</c> is never forgotten or replaced here: when the authorization server says it doesn't know that
        /// client, the error says to pass a new id or log out of that server; a refused sign-in (such as Deny) says nothing more.
        /// </summary>
        /// <param name="server">The server's MCP endpoint, such as <c>https://dev.bambot.net/mcp</c>.</param>
        /// <param name="scope">The scopes to ask for, space-separated; <see cref="DefaultScope"/> when null or blank.</param>
        /// <param name="clientId">A client id the authorization server registered ahead of time, or null to register.</param>
        /// <param name="cancellationToken">Cancels the sign-in.</param>
        /// <returns>The scopes granted.</returns>
        public async Task<string> LoginAsync(Uri server, string? scope, string? clientId = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(server);
            using IDisposable held = await _store.LockAsync(server, LockTimeout, cancellationToken).ConfigureAwait(false);
            HttpClient http = OauthClient();
            OauthServerProfile profile = await new OauthDiscovery(http).DiscoverAsync(server, cancellationToken).ConfigureAwait(false);
            string issuer = profile.Server.Issuer ?? throw new OauthClientException($"{server}'s authorization server names no issuer.");
            Output.WriteLine($"{server} signs in with {ServerText.Printable(issuer)}.");

            List<string> scopes = (string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (!scopes.Contains("offline_access", StringComparer.Ordinal))
            {
                scopes.Add("offline_access");
            }

            string? given = string.IsNullOrWhiteSpace(clientId) ? null : clientId.Trim();
            McpCredentials? saved = _store.Read(server);
            bool reuse = saved is not null
                && string.Equals(saved.Issuer, issuer, StringComparison.Ordinal)
                && string.Equals(saved.Server, server.AbsoluteUri, StringComparison.Ordinal)
                && (given is null || string.Equals(saved.ClientId, given, StringComparison.Ordinal));
            if (saved is not null && !reuse)
            {
                saved.Key.Dispose();
                // A client someone gave with --clientId is never swapped for one bam registers without being told to.
                if (saved.PreRegistered && given is null)
                {
                    throw new OauthClientException($"The saved client {ServerText.Printable(saved.ClientId)} for {server} was given with --clientId for {ServerText.Printable(saved.Issuer ?? "another issuer")}, and {server} now signs in with {ServerText.Printable(issuer)}. Run login with --clientId again, or bam mcp logout --server={server} first to let bam register.");
                }
            }

            using (LoopbackRedirect redirect = LoopbackRedirect.Start())
            {
                string client;
                DpopProofSigner key;
                if (reuse)
                {
                    client = saved!.ClientId;
                    key = saved.Key;
                }
                else if (given is not null)
                {
                    client = given;
                    key = DpopProofSigner.Create();
                    // Saved only once the sign-in succeeds, so a mistyped id never replaces a sign-in that works.
                    Output.WriteLine($"Using client {ServerText.Printable(client)} with {ServerText.Printable(issuer)}.");
                }
                else
                {
                    PublicClientRegistration registration = await new PublicClientRegistrar(http)
                        .RegisterAsync(profile, ClientName, redirect.Uri, RegisteredScopes, cancellationToken).ConfigureAwait(false);
                    client = registration.ClientId!;
                    key = DpopProofSigner.Create();
                    _store.SaveClient(server, client, key, issuer);
                    Output.WriteLine($"Registered with {ServerText.Printable(issuer)}.");
                }

                using (key)
                {
                    Output.WriteLine("Opening your browser to sign in. Waiting for it to come back...");
                    LoopbackSignIn loopback = new LoopbackSignIn(_browser)
                    {
                        ShowAuthorizationUri = uri => Output.WriteLine($"If no browser opens, go to: {uri.AbsoluteUri}")
                    };
                    LoopbackSignInResult signIn;
                    try
                    {
                        signIn = await loopback.SignInAsync(redirect, profile, client, scopes, key, SignInTimeout, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OauthClientException ex) when (reuse && !saved!.PreRegistered && ForgetsTheClient(ex))
                    {
                        if (await ClientIsUnknownAsync(http, profile, client, key, server, saved, cancellationToken).ConfigureAwait(false))
                        {
                            // The authorization server has forgotten the client (unused too long, or reset); it shows that on its own
                            // page and never comes back.  Forget it here too, so the next sign-in registers again.
                            _store.Forget(server);
                            string knows = saved.RefreshToken is null ? "may no longer know" : "no longer knows";
                            throw new OauthClientException($"{ex.Message} {ServerText.Printable(issuer)} {knows} bam's client, so it's forgotten here: run bam mcp login again and it registers afresh.", ex.Status, ex.Error);
                        }

                        throw;
                    }
                    catch (OauthClientException ex) when (reuse && saved!.PreRegistered && ForgetsTheClient(ex))
                    {
                        // A client given with --clientId is the operator's to replace, so it's kept; say what to do if it's unknown now.
                        throw new OauthClientException($"{ex.Message} If {ServerText.Printable(issuer)} no longer knows the client {ServerText.Printable(client)} you gave with --clientId, ask for a new id and run bam mcp login --server={server} --clientId=<id>, or run bam mcp logout --server={server} to let bam register.", ex.Status, ex.Error);
                    }

                    OauthTokens tokens = await new DpopTokenClient(http, profile, client, key, _clock)
                        .RedeemAsync(signIn.Code, signIn.Verifier, signIn.RedirectUri, cancellationToken).ConfigureAwait(false);
                    if (!reuse && given is not null)
                    {
                        _store.SaveClient(server, client, key, issuer, preRegistered: true);
                    }

                    _store.SaveTokens(server, tokens.RefreshToken, tokens.Scope);
                    _store.SetDefaultServer(server);
                    Output.WriteLine($"Signed in to {server} with {(tokens.Scope.Length == 0 ? "no scopes named" : ServerText.Printable(tokens.Scope))}.");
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
        public Task<McpToolResult> CallAsync(Uri? server, string tool, IEnumerable<string> arguments, CancellationToken cancellationToken = default)
        {
            return CallAsync(server, tool, McpHttpClient.ParseArguments(arguments), cancellationToken);
        }

        /// <summary>Calls one of the server's tools with its arguments as a JSON object.</summary>
        /// <param name="server">The server, or null for the default.</param>
        /// <param name="tool">The tool's name.</param>
        /// <param name="parsed">The arguments object.</param>
        /// <param name="cancellationToken">Cancels the call.</param>
        /// <returns>What the tool answered.</returns>
        public async Task<McpToolResult> CallAsync(Uri? server, string tool, JsonObject parsed, CancellationToken cancellationToken = default)
        {
            return (await RunCallAsync(server, tool, parsed, cancellationToken).ConfigureAwait(false)).Result;
        }

        /// <summary>
        /// Calls one of the server's tools and carries it through any approval: shows the approval link once (opens it, and
        /// prints it in case no browser opens), waits and retries by itself until the call is approved and runs, is refused
        /// or times out, and says now and then that it's still waiting.  A production call shows no link: it says it waits
        /// for the owner.  Cancelling (Ctrl+C) while it waits sends <c>cancel</c> once so the approval ends.
        /// </summary>
        /// <param name="server">The server, or null for the default.</param>
        /// <param name="tool">The tool's name.</param>
        /// <param name="parsed">The arguments object.</param>
        /// <param name="cancellationToken">Stops the call; a call waiting for an approval cancels it first.</param>
        /// <returns>How the call ended.</returns>
        public async Task<McpToolCallOutcome> RunCallAsync(Uri? server, string tool, JsonObject parsed, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tool);
            ArgumentNullException.ThrowIfNull(parsed);
            Output.WriteLine($"Calling {ServerText.Printable(tool)}. If it needs an approval, bam shows the approval link and waits until the call is approved, refused or times out; Ctrl+C stops waiting and cancels the approval.");
            return await WithClientAsync(server, (mcp, token) =>
            {
                McpToolCallRunner runner = new McpToolCallRunner(mcp, new McpApprovalConsole(Output, _browser), _clock)
                {
                    MaxRounds = MaxApprovalRounds,
                    MaxWait = MaxApprovalWait,
                    Delay = RoundDelay ?? ((delay, waiting) => Task.Delay(delay, _clock, waiting))
                };
                return runner.CallAsync(tool, parsed, token);
            }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Signs out of a server: forgets its client id, key and refresh token, and says where the grant can be ended,
        /// naming the authorization server this sign-in was made with (dev.whoiam.is for dev.bambot.net, not whoiam.is).
        /// </summary>
        /// <param name="server">The server, or null for the default.</param>
        /// <returns>What to tell the person.</returns>
        public string Logout(Uri? server)
        {
            Uri target = server ?? _store.DefaultServer() ?? throw new OauthClientException("There's no server to sign out of. Name one with --server.");
            using (_store.LockAsync(target, LockTimeout, CancellationToken.None).GetAwaiter().GetResult())
            {
                // A sign-in that can't be read is still forgotten: only the hint loses the issuer's name.
                string? issuer = null;
                try
                {
                    McpCredentials? saved = _store.Read(target);
                    issuer = saved?.Issuer;
                    saved?.Key.Dispose();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    issuer = null;
                }
                if (!_store.Forget(target))
                {
                    return "There was no sign-in to forget.";
                }

                string where = string.IsNullOrWhiteSpace(issuer)
                    ? "on the authorization server you signed in with"
                    : $"on {ServerText.Printable(issuer)}";
                return $"Signed out of {target} on this machine. The grant stays until it expires or you disconnect {ClientName} under Connected apps {where}.";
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
        /// The lines to print for a tool's answer: each content item's text made printable (<see cref="PrintableToolText"/>),
        /// or its type for content that isn't text, and one line saying so when the tool sent no text at all (an empty
        /// folder, for instance), so an empty answer never looks like a lost one.
        /// </summary>
        /// <param name="result">The tool's answer.</param>
        /// <returns>The lines.</returns>
        public static IReadOnlyList<string> ResultLines(McpToolResult result)
        {
            ArgumentNullException.ThrowIfNull(result);
            List<string> lines = result.Content
                .Select(content => content.Text is null ? $"({ServerText.Printable(content.Type)} content)" : PrintableToolText(content.Text))
                .ToList();
            if (lines.All(string.IsNullOrWhiteSpace))
            {
                return new[] { result.IsError ? "(The tool reported an error with no visible text.)" : "(The tool returned no visible text.)" };
            }

            return lines;
        }

        /// <summary>
        /// Writes a tool's answer to <see cref="Output"/>, as <see cref="ResultLines"/> gives it. The text is written as it
        /// is, never used as a format string, so braces in it (JSON, code) print as they are.
        /// </summary>
        /// <param name="result">The tool's answer.</param>
        public void WriteResult(McpToolResult result)
        {
            foreach (string line in ResultLines(result))
            {
                Output.WriteLine(line);
            }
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

        /// <summary>
        /// Reads a <c>--args</c> value: a JSON object when it starts with <c>{</c>, sent exactly as written (the way to pass a
        /// value holding <c>;</c> or surrounding spaces), otherwise <c>name=value</c> pairs split on <c>;</c>.
        /// </summary>
        /// <param name="value">The value, or null.</param>
        /// <returns>The arguments object.</returns>
        /// <exception cref="McpClientException">The value starts with <c>{</c> but isn't a JSON object, or a pair has no name.</exception>
        public static JsonObject ParseToolArguments(string? value)
        {
            if (value is not null && value.TrimStart().StartsWith('{'))
            {
                try
                {
                    JsonObject parsed = JsonNode.Parse(value) as JsonObject ?? throw new McpClientException("--args starts with { but isn't a JSON object.");
                    _ = parsed.Count;
                    return parsed;
                }
                catch (System.Text.Json.JsonException ex)
                {
                    throw new McpClientException($"--args starts with {{ but isn't a JSON object: {ServerText.Printable(ex.Message)}");
                }
                catch (ArgumentException)
                {
                    throw new McpClientException("--args names an argument twice.");
                }
            }

            try
            {
                return McpHttpClient.ParseArguments(SplitArguments(value));
            }
            catch (ArgumentException ex)
            {
                throw new McpClientException(ex.Message.Split(" (Parameter", 2)[0]);
            }
        }

        /// <summary>
        /// Whether a failed sign-in might mean the client is unknown: an error the authorization server sent back to the
        /// redirect (such as <c>access_denied</c>) shows it still knows the client, unless the error says otherwise.
        /// </summary>
        private static bool ForgetsTheClient(OauthClientException ex)
        {
            return ex.Error is null || ex.Error == "invalid_client" || ex.Error == "unauthorized_client";
        }

        /// <summary>
        /// After a failed sign-in with a saved client, tells "the authorization server forgot the client" from anything else
        /// (a closed tab, a wrong state): it tries the saved refresh token, which is refused as <c>invalid_client</c> only
        /// when the client is unknown.  A refresh that works is kept, so the earlier sign-in still stands.  With no refresh
        /// token there's no working sign-in to lose, so the client is treated as unknown.
        /// </summary>
        private async Task<bool> ClientIsUnknownAsync(HttpClient http, OauthServerProfile profile, string client, DpopProofSigner key, Uri server, McpCredentials saved, CancellationToken cancellationToken)
        {
            if (saved.RefreshToken is null)
            {
                return true;
            }

            try
            {
                OauthTokens refreshed = await new DpopTokenClient(http, profile, client, key, _clock).RefreshAsync(saved.RefreshToken, cancellationToken).ConfigureAwait(false);
                _store.SaveTokens(server, refreshed.RefreshToken, refreshed.Scope);
                Output.WriteLine($"Your earlier sign-in to {server} still works and is kept.");
                return false;
            }
            catch (OauthClientException probe) when (probe.Error == "invalid_client")
            {
                return true;
            }
            catch (OauthClientException probe) when (probe.Error == "invalid_grant")
            {
                _store.SaveTokens(server, null, saved.Scope);
                return false;
            }
            catch (OauthClientException)
            {
                return false;
            }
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
                    string again = saved.PreRegistered
                        ? $"Run: bam mcp login --server={target}, which uses the client {ServerText.Printable(saved.ClientId)} you gave with --clientId. If the authorization server no longer knows it, add --clientId=<new id>, or run bam mcp logout --server={target} to let bam register."
                        : $"Run: bam mcp login --server={target}";
                    throw new OauthClientException($"You aren't signed in to {target}. {again}");
                }

                HttpClient http = OauthClient();
                OauthServerProfile profile = await new OauthDiscovery(http).DiscoverAsync(target, cancellationToken).ConfigureAwait(false);
                // The refresh token goes only to the issuer that gave it out, and only for the exact server it was saved for.
                if (!string.Equals(saved.Issuer, profile.Server.Issuer, StringComparison.Ordinal) || !string.Equals(saved.Server, target.AbsoluteUri, StringComparison.Ordinal))
                {
                    string why = string.Equals(saved.Issuer, profile.Server.Issuer, StringComparison.Ordinal)
                        ? $"The saved sign-in for {target} was made for a different address"
                        : $"{target} now signs in with {ServerText.Printable(profile.Server.Issuer)}, not {ServerText.Printable(saved.Issuer ?? "the issuer it signed in with")}";
                    throw new OauthClientException($"{why}, so it wasn't sent. Run: bam mcp login --server={target}");
                }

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
                catch (OauthClientException ex) when (ex.Error == "invalid_client" && saved.PreRegistered)
                {
                    // A client someone gave with --clientId is kept for them to replace; only its sign-in is over.
                    _store.SaveTokens(target, null, saved.Scope);
                    throw new OauthClientException($"{ServerText.Printable(profile.Server.Issuer)} no longer knows the client {ServerText.Printable(saved.ClientId)} you gave with --clientId, so the sign-in to {target} has ended. Ask for a new client id and run bam mcp login --server={target} --clientId=<id>, or run bam mcp logout --server={target} to let bam register.", ex.Status, ex.Error);
                }
                catch (OauthClientException ex) when (ex.Error == "invalid_client")
                {
                    // The authorization server no longer knows the client: forget it, so the next sign-in registers again.
                    _store.Forget(target);
                    throw new OauthClientException($"{ServerText.Printable(profile.Server.Issuer)} no longer knows bam's client, so the sign-in to {target} has ended. Run: bam mcp login --server={target}", ex.Status, ex.Error);
                }

                _store.SaveTokens(target, current.RefreshToken, current.Scope);
                DpopTokenSession session = new DpopTokenSession(tokens, current, saved.Key, _clock);
                session.TokensChanged += (sender, args) => _store.SaveTokens(target, args.Tokens.RefreshToken, args.Tokens.Scope);
                // The MCP client keeps its own time limits (a tool call may run for minutes), and closes its session when done.
                HttpClient mcpHttp = new HttpClient(new DpopHttpHandler(session, _network), false) { Timeout = Timeout.InfiniteTimeSpan };
                await using (McpHttpClient mcp = new McpHttpClient(mcpHttp, target, typeof(McpCommand).Assembly.GetName().Version?.ToString() ?? "1.0.0") { ToolCallTimeout = TimeSpan.FromMinutes(ToolCallMinutes), PreferLatestProtocol = PreferLatestProtocol })
                {
                    return await act(mcp, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
