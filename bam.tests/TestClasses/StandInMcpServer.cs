using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Bam.Protocol;
using Bam.Protocol.Client.Oauth;

namespace Bam.Tests.TestClasses
{
    /// <summary>
    /// A stand-in for bambot's <c>/mcp</c> and dev.whoiam.is, for the <c>bam mcp</c> tests: discovery documents,
    /// self-registration, a token endpoint that binds codes and tokens to PKCE, <c>resource</c> and the DPoP key (with
    /// refresh-token rotation), and an MCP endpoint that checks the token and its proof with the real
    /// <see cref="DpopProofVerifier"/>.
    /// </summary>
    internal sealed class StandInMcpServer : HttpMessageHandler
    {
        internal static readonly Uri Resource = new Uri("https://mcp.test/mcp");
        internal static readonly Uri TokenEndpoint = new Uri("https://id.test/oauth/token");

        private readonly DpopProofVerifier _verifier;
        private readonly Dictionary<string, string[]> _codes = new Dictionary<string, string[]>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _accessTokens = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _refreshTokens = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> _clients = new HashSet<string>(StringComparer.Ordinal);
        private int _serial;

        internal StandInMcpServer(TimeProvider clock)
        {
            _verifier = new DpopProofVerifier(new JtiStore(), clock);
        }

        internal int Registrations { get; private set; }

        internal int Refreshes { get; private set; }

        internal int McpCalls { get; private set; }

        internal string? LastScopeRequested { get; private set; }

        internal int SessionsClosed { get; private set; }

        internal HashSet<string> IssuedSecrets { get; } = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>How long an access token lasts, in seconds; whoiam.is gives 600.</summary>
        internal int ExpiresIn { get; set; } = 600;

        /// <summary>The last refresh token issued.</summary>
        internal string? LastRefreshToken { get; private set; }

        /// <summary>The authorization server the resource names; change it to move the resource to another issuer.</summary>
        internal string AuthorizationServer { get; set; } = "https://id.test";

        /// <summary>Appended to every granted scope in a token reply, to send hostile text.</summary>
        internal string ScopeSuffix { get; set; } = string.Empty;

        /// <summary>Token requests that reached https://other.test.</summary>
        internal int OtherTokenPosts { get; private set; }

        /// <summary>Whether <c>/mcp</c> speaks MCP 2026-07-28 (<c>server/discover</c>, no session); false plays a 2025-11-25 server.</summary>
        internal bool Latest { get; set; }

        /// <summary>The approval link <c>file_write</c> sends.</summary>
        internal string ApprovalLink { get; set; } = "https://mcp.test/approvals/a-1";

        /// <summary>A production call: no link, it waits for the owner.</summary>
        internal bool ApprovalProduction { get; set; }

        /// <summary>The request state every "input required" answer carries.</summary>
        internal string ApprovalState { get; set; } = "a-1|\"opaque\"/+=";

        /// <summary>How many state-only rounds come before the ending; -1 never ends.</summary>
        internal int ApprovalStateOnlyRounds { get; set; } = 2;

        /// <summary>The ending: "ran" runs the tool, any other text is the refusal the server answers with.</summary>
        internal string ApprovalEnding { get; set; } = "ran";

        /// <summary>Sends the link again with every state-only round, to show the client shows it once.</summary>
        internal bool ApprovalLinkEveryRound { get; set; }

        /// <summary>A 2025-11-25 approved call is held after the elicitation is answered until the request is stopped.</summary>
        internal bool ApprovalHoldLegacyForever { get; set; }

        /// <summary>
        /// A 2026-07-28 approved call runs the tool on its concluding round, then holds the answer until the request is
        /// stopped (or ten seconds pass), as bambot does when Ctrl+C lands after the run and before the answer arrives.
        /// A later cancel is answered with bambot's "already ran" sentence.
        /// </summary>
        internal bool ApprovalRunThenHold { get; set; }

        /// <summary>Called once the held call has run, to press Ctrl+C at that moment.</summary>
        internal Action? AfterApprovalRun { get; set; }

        /// <summary>The text of each answer to a <c>cancel</c> or <c>decline</c>, in order.</summary>
        internal List<string> CancelAnswers { get; } = new List<string>();

        /// <summary>The request ids named by <c>notifications/cancelled</c>, in order.</summary>
        internal List<int> CancelledRequests { get; } = new List<int>();

        /// <summary>The JSON-RPC id of each approval-path tool call, in order.</summary>
        internal List<int> ApprovalCallIds { get; } = new List<int>();

        /// <summary>How long a state-only round is held.</summary>
        internal TimeSpan ApprovalHold { get; set; } = TimeSpan.Zero;

        /// <summary>1-based <c>file_write</c> posts answered 429.</summary>
        internal HashSet<int> ApprovalTooManyOn { get; } = new HashSet<int>();

        /// <summary>The <c>file_write</c> params received, in order.</summary>
        internal List<JsonObject> ApprovalCalls { get; } = new List<JsonObject>();

        /// <summary>Answers to a 2025-11-25 <c>elicitation/create</c>.</summary>
        internal List<string> ElicitationAnswers { get; } = new List<string>();

        /// <summary>How many times <c>file_write</c> ran.</summary>
        internal int ApprovalRuns { get; private set; }

        /// <summary>The MCP methods posted, in order.</summary>
        internal List<string> McpMethods { get; } = new List<string>();

        private int _approvalWaits;
        private TaskCompletionSource<string>? _elicitationAnswer;

        internal void RevokeRefreshTokens() => _refreshTokens.Clear();

        /// <summary>Forgets every client, as whoiam.is does with one unused for 30 days.</summary>
        internal void ForgetClients() => _clients.Clear();

        /// <summary>Registers a client ahead of time, as an operator would.</summary>
        internal void PreRegister(string clientId) => _clients.Add(clientId);

        /// <summary>Plays the sign-in page: issues a code bound to what the authorization request named, or null for a client it doesn't know (whoiam.is says so on its own page and never redirects).</summary>
        internal string? Authorize(IReadOnlyDictionary<string, string> query)
        {
            LastScopeRequested = query["scope"];
            if (!_clients.Contains(query["client_id"]))
            {
                return null;
            }

            string code = "code-" + Interlocked.Increment(ref _serial);
            _codes[code] = new[] { query["client_id"], query["redirect_uri"], query["code_challenge"], query["dpop_jkt"], query["scope"], query["resource"] };
            return code;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.GetLeftPart(UriPartial.Path);
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            if (url.StartsWith("https://other.test/", StringComparison.Ordinal))
            {
                return OtherIssuer(url);
            }

            if (url.StartsWith("https://id.test/.well-known/oauth-authorization-server", StringComparison.Ordinal))
            {
                url = "https://id.test/.well-known/oauth-authorization-server";
            }

            switch (url)
            {
                case "https://mcp.test/.well-known/oauth-protected-resource/mcp":
                    return Json(HttpStatusCode.OK, new JsonObject { ["resource"] = Resource.ToString(), ["authorization_servers"] = new JsonArray(AuthorizationServer) });
                case "https://id.test/.well-known/oauth-authorization-server":
                    return Json(HttpStatusCode.OK, new JsonObject
                    {
                        ["issuer"] = AuthorizationServer,
                        ["authorization_endpoint"] = "https://id.test/oauth/authorize",
                        ["token_endpoint"] = TokenEndpoint.ToString(),
                        ["registration_endpoint"] = "https://id.test/oauth/register",
                        ["code_challenge_methods_supported"] = new JsonArray("S256")
                    });
                case "https://id.test/oauth/register":
                    Registrations++;
                    _clients.Add("dyn_" + Registrations);
                    JsonObject registration = JsonNode.Parse(body)!.AsObject();
                    return Json(HttpStatusCode.Created, new JsonObject { ["client_id"] = "dyn_" + Registrations, ["scope"] = registration["scope"]?.GetValue<string>() });
                case "https://id.test/oauth/token":
                    return await TokenAsync(request, body);
                case "https://mcp.test/mcp":
                    return await McpAsync(request, body, cancellationToken);
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private HttpResponseMessage OtherIssuer(string url)
        {
            if (url == "https://other.test/oauth/token")
            {
                OtherTokenPosts++;
                return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "invalid_grant" });
            }

            return url == "https://other.test/.well-known/oauth-authorization-server"
                ? Json(HttpStatusCode.OK, new JsonObject
                {
                    ["issuer"] = "https://other.test",
                    ["authorization_endpoint"] = "https://other.test/oauth/authorize",
                    ["token_endpoint"] = "https://other.test/oauth/token",
                    ["registration_endpoint"] = "https://other.test/oauth/register",
                    ["code_challenge_methods_supported"] = new JsonArray("S256")
                })
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private async Task<HttpResponseMessage> TokenAsync(HttpRequestMessage request, string body)
        {
            string? proof = request.Headers.TryGetValues("DPoP", out IEnumerable<string>? values) ? values.Single() : null;
            DpopProofResult checkedProof = await _verifier.VerifyAsync(proof, "POST", TokenEndpoint, null);
            Dictionary<string, string> form = body.Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(pair => Uri.UnescapeDataString(pair[0].Replace('+', ' ')), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));
            if (!checkedProof.IsValid || form.GetValueOrDefault("resource") != Resource.ToString())
            {
                return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "invalid_request" });
            }

            if (!_clients.Contains(form.GetValueOrDefault("client_id") ?? string.Empty))
            {
                return Json(HttpStatusCode.Unauthorized, new JsonObject { ["error"] = "invalid_client", ["error_description"] = "The client isn't known." });
            }

            string jkt = checkedProof.Proof!.Jkt;
            string scope;
            if (form["grant_type"] == "authorization_code")
            {
                if (!_codes.Remove(form["code"], out string[]? code) || code[0] != form["client_id"] || code[1] != form["redirect_uri"]
                    || code[2] != PkceChallenge.ChallengeOf(form["code_verifier"]) || code[3] != jkt)
                {
                    return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "invalid_grant" });
                }

                scope = code[4];
            }
            else
            {
                Refreshes++;
                if (!_refreshTokens.Remove(form["refresh_token"], out string? bound) || !bound.StartsWith(jkt + " ", StringComparison.Ordinal))
                {
                    return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "invalid_grant", ["error_description"] = "The refresh token was refused." });
                }

                scope = bound.Substring(jkt.Length + 1);
            }

            string access = "at-" + Interlocked.Increment(ref _serial) + "-secret";
            string refresh = "rt-" + Interlocked.Increment(ref _serial) + "-secret";
            _accessTokens[access] = jkt;
            _refreshTokens[refresh] = jkt + " " + scope;
            IssuedSecrets.Add(access);
            IssuedSecrets.Add(refresh);
            LastRefreshToken = refresh;
            return Json(HttpStatusCode.OK, new JsonObject { ["access_token"] = access, ["token_type"] = "DPoP", ["expires_in"] = ExpiresIn, ["refresh_token"] = refresh, ["scope"] = scope + ScopeSuffix });
        }

        private async Task<HttpResponseMessage> McpAsync(HttpRequestMessage request, string body, CancellationToken cancellationToken)
        {
            McpCalls++;
            AuthenticationHeaderValue? authorization = request.Headers.Authorization;
            if (authorization is null)
            {
                HttpResponseMessage challenge = Json(HttpStatusCode.Unauthorized, new JsonObject { ["code"] = "unauthorized", ["message"] = "Sign in." });
                challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("DPoP", "algs=\"ES256\", resource_metadata=\"https://mcp.test/.well-known/oauth-protected-resource/mcp\""));
                return challenge;
            }

            string? proof = request.Headers.TryGetValues("DPoP", out IEnumerable<string>? values) ? values.Single() : null;
            DpopProofResult checkedProof = await _verifier.VerifyAsync(proof, request.Method.Method, Resource, authorization.Parameter);
            if (authorization.Scheme != "DPoP" || authorization.Parameter is null || !_accessTokens.TryGetValue(authorization.Parameter, out string? jkt)
                || !checkedProof.IsValid || checkedProof.Proof!.Jkt != jkt)
            {
                HttpResponseMessage refused = Json(HttpStatusCode.Unauthorized, new JsonObject { ["code"] = "unauthorized", ["message"] = "The token or proof was refused." });
                refused.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("DPoP", "error=\"invalid_token\""));
                return refused;
            }

            if (request.Method == HttpMethod.Delete)
            {
                SessionsClosed++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            JsonObject message = JsonNode.Parse(body)!.AsObject();
            if (!message.ContainsKey("method"))
            {
                string answered = message["result"]?["action"]?.GetValue<string>() ?? "none";
                ElicitationAnswers.Add(answered);
                _elicitationAnswer?.TrySetResult(answered);
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            McpMethods.Add(message["method"]!.GetValue<string>());
            if (!message.ContainsKey("id"))
            {
                if (message["method"]!.GetValue<string>() == "notifications/cancelled" && message["params"]?["requestId"] is JsonValue cancelled && cancelled.TryGetValue(out int cancelledId))
                {
                    CancelledRequests.Add(cancelledId);
                }

                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            string method = message["method"]!.GetValue<string>();
            if (method == "server/discover")
            {
                return Json(HttpStatusCode.OK, Latest
                    ? new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]!.DeepClone(), ["result"] = new JsonObject { ["supportedVersions"] = new JsonArray("2026-07-28"), ["capabilities"] = new JsonObject(), ["_meta"] = new JsonObject { ["io.modelcontextprotocol/serverInfo"] = new JsonObject { ["name"] = "bambot" } } } }
                    : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]!.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" } });
            }

            if (method == "tools/call" && message["params"]?["name"]?.GetValue<string>() == "file_write")
            {
                return await ApprovalAsync(message["id"]!.DeepClone(), message["params"]!.AsObject(), request, cancellationToken);
            }
            JsonObject result = method switch
            {
                "initialize" => new JsonObject { ["protocolVersion"] = "2025-11-25", ["serverInfo"] = new JsonObject { ["name"] = "bambot" } },
                "tools/list" => new JsonObject { ["tools"] = new JsonArray(new JsonObject { ["name"] = "directory_list", ["description"] = "Lists a folder." }, new JsonObject { ["name"] = "file_read", ["description"] = "Reads a file." }) },
                _ => new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message["params"]!["name"]!.GetValue<string>() + " " + (message["params"]!["arguments"]?["path"]?.GetValue<string>() ?? "(none)") }),
                    ["isError"] = message["params"]!["name"]!.GetValue<string>() == "broken"
                }
            };
            HttpResponseMessage answer = Json(HttpStatusCode.OK, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]!.DeepClone(), ["result"] = result });
            if (method == "initialize")
            {
                answer.Headers.Add("Mcp-Session-Id", "s-" + Interlocked.Increment(ref _serial));
            }

            return answer;
        }

        // bambot's approval path (bambot#506/#524) on the MCP C# SDK's wire shapes: the link once, then the state alone,
        // then the ending; for a 2025-11-25 client, elicitation/create on the call's stream and the ending after the answer.
        private async Task<HttpResponseMessage> ApprovalAsync(JsonNode id, JsonObject parameters, HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ApprovalCalls.Add((JsonObject)parameters.DeepClone());
            ApprovalCallIds.Add(id.GetValue<int>());
            if (ApprovalTooManyOn.Contains(ApprovalCalls.Count))
            {
                HttpResponseMessage slow = Json(HttpStatusCode.TooManyRequests, new JsonObject { ["code"] = "too_many_requests", ["message"] = "Too many requests; wait and try again." });
                slow.Headers.Add("Retry-After", "1");
                return slow;
            }

            if (!Latest)
            {
                // 2025-11-25 has no inputResponses or requestState: a real older server ignores them, so every call is a new call.
                return Legacy(id, cancellationToken);
            }

            string? action = parameters["inputResponses"]?["approval"]?["action"]?.GetValue<string>();
            if (action is "decline" or "cancel")
            {
                string refusal = ApprovalRuns > 0
                    ? "This approved call to 'file_write' already ran. Call again to ask for a new approval."
                    : "'file_write' didn't run: it was declined in your client. Nothing ran.";
                CancelAnswers.Add(refusal);
                return Answer(id, Text(refusal, true));
            }

            string? state = parameters["requestState"]?.GetValue<string>();
            if (state is null || (ApprovalLinkEveryRound && state == ApprovalState && _approvalWaits < ApprovalStateOnlyRounds))
            {
                if (state is not null)
                {
                    Interlocked.Increment(ref _approvalWaits);
                }

                JsonObject first = new JsonObject { ["requestState"] = ApprovalState, ["resultType"] = "input_required" };
                if (!ApprovalProduction)
                {
                    first["inputRequests"] = new JsonObject
                    {
                        ["approval"] = new JsonObject
                        {
                            ["method"] = "elicitation/create",
                            ["params"] = new JsonObject { ["mode"] = "url", ["elicitationId"] = "a-1", ["url"] = ApprovalLink, ["message"] = "Approve or deny: file_write \u001b]8;;evil\u0007 \u202Egnp.exe" }
                        }
                    };
                }

                return Answer(id, first);
            }

            if (state != ApprovalState)
            {
                return Answer(id, Text("That approval isn't waiting any more: it ended (bambot may have restarted), or it isn't for this call. Call again to ask for a new approval.", true));
            }

            int waited = Interlocked.Increment(ref _approvalWaits);
            if (ApprovalStateOnlyRounds < 0 || waited <= ApprovalStateOnlyRounds)
            {
                if (ApprovalHold > TimeSpan.Zero)
                {
                    await Task.Delay(ApprovalHold);
                }

                return Answer(id, new JsonObject { ["requestState"] = ApprovalState, ["resultType"] = "input_required" });
            }

            if (ApprovalRunThenHold)
            {
                JsonObject ran = Conclude();
                AfterApprovalRun?.Invoke();
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                return Answer(id, ran);
            }

            return Answer(id, Conclude());
        }

        private JsonObject Conclude()
        {
            if (ApprovalEnding != "ran")
            {
                return Text(ApprovalEnding, true);
            }

            if (ApprovalRuns > 0)
            {
                return Text("This approved call to 'file_write' already ran. Call again to ask for a new approval.", true);
            }

            ApprovalRuns++;
            return Text("wrote demo.txt", false);
        }

        private HttpResponseMessage Legacy(JsonNode id, CancellationToken cancellationToken)
        {
            Channel<string> events = Channel.CreateUnbounded<string>();
            _elicitationAnswer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
            {
                if (!ApprovalProduction)
                {
                    JsonObject elicit = new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = 7,
                        ["method"] = "elicitation/create",
                        ["params"] = new JsonObject { ["mode"] = "url", ["elicitationId"] = "a-1", ["url"] = ApprovalLink, ["message"] = "Approve or deny: file_write" }
                    };
                    await events.Writer.WriteAsync("event: message\ndata: " + elicit.ToJsonString() + "\n\n");
                    string answer = await _elicitationAnswer.Task;
                    if (answer != "accept")
                    {
                        await events.Writer.WriteAsync("event: message\ndata: " + Envelope(id, Text("'file_write' didn't run: it was declined in your client. Nothing ran.", true)).ToJsonString() + "\n\n");
                        events.Writer.TryComplete();
                        return;
                    }
                }

                if (ApprovalHoldLegacyForever)
                {
                    try
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        events.Writer.TryComplete();
                        return;
                    }
                }

                await events.Writer.WriteAsync("event: message\ndata: " + Envelope(id, Conclude()).ToJsonString() + "\n\n");
                events.Writer.TryComplete();
            });
            StreamContent content = new StreamContent(new ChannelStream(events.Reader));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        private static JsonObject Text(string text, bool isError) => new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = isError };

        private static JsonObject Envelope(JsonNode id, JsonObject result) => new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };

        private static HttpResponseMessage Answer(JsonNode id, JsonObject result)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("event: message\ndata: " + Envelope(id, result).ToJsonString() + "\n\n", Encoding.UTF8, "text/event-stream") };
        }

        private sealed class ChannelStream : Stream
        {
            private readonly ChannelReader<string> _reader;
            private byte[] _pending = Array.Empty<byte>();
            private int _offset;

            public ChannelStream(ChannelReader<string> reader)
            {
                _reader = reader;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => 0;
                set => throw new NotSupportedException();
            }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_offset >= _pending.Length)
                {
                    if (!await _reader.WaitToReadAsync(cancellationToken) || !_reader.TryRead(out string? next))
                    {
                        return 0;
                    }

                    _pending = Encoding.UTF8.GetBytes(next);
                    _offset = 0;
                }

                int n = Math.Min(buffer.Length, _pending.Length - _offset);
                _pending.AsMemory(_offset, n).CopyTo(buffer);
                _offset += n;
                return n;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static HttpResponseMessage Json(HttpStatusCode status, JsonObject body)
        {
            return new HttpResponseMessage(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        }

        private sealed class JtiStore : IRequestProofNonceStore
        {
            private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal);

            public NonceClaimResult TryClaim(string scope, string nonce, DateTimeOffset expiresAt, DateTimeOffset now)
            {
                return _used.Add(scope + "|" + nonce) ? NonceClaimResult.Claimed : NonceClaimResult.AlreadyUsed;
            }
        }
    }

    /// <summary>Plays the browser for <c>bam mcp login</c>: signs in on the stand-in and goes back to the loopback redirect.</summary>
    internal sealed class StandInBrowser : IBrowserLauncher
    {
        private readonly StandInMcpServer _server;

        internal StandInBrowser(StandInMcpServer server)
        {
            _server = server;
        }

        /// <summary>The person presses Deny: the sign-in page goes back with <c>error=access_denied</c>.</summary>
        internal bool Deny { get; init; }

        /// <summary>The person closes the tab: nothing goes back.</summary>
        internal bool Closes { get; init; }

        /// <summary>The approval pages opened.</summary>
        internal List<string> ApprovalPages { get; } = new List<string>();

        public void Open(Uri uri)
        {
            if (uri.AbsolutePath.StartsWith("/approvals/", StringComparison.Ordinal))
            {
                ApprovalPages.Add(uri.AbsoluteUri);
                return;
            }

            IReadOnlyDictionary<string, string> query = LoopbackRedirect.Query(uri.PathAndQuery);
            if (Closes)
            {
                return;
            }

            if (Deny)
            {
                string denied = $"{query["redirect_uri"]}?error=access_denied&error_description=no&state={Uri.EscapeDataString(query["state"])}&iss={Uri.EscapeDataString("https://id.test")}";
                _ = Task.Run(async () =>
                {
                    using (HttpClient browser = new HttpClient())
                    {
                        await browser.GetAsync(denied);
                    }
                });
                return;
            }

            string? code = _server.Authorize(query);
            if (code is null)
            {
                return;
            }

            string back = $"{query["redirect_uri"]}?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(query["state"])}";
            _ = Task.Run(async () =>
            {
                using (HttpClient browser = new HttpClient())
                {
                    await browser.GetAsync(back);
                }
            });
        }
    }
}
