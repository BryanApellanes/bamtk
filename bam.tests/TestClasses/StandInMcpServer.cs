using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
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
                    return await McpAsync(request, body);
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

        private async Task<HttpResponseMessage> McpAsync(HttpRequestMessage request, string body)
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
            if (!message.ContainsKey("id"))
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            string method = message["method"]!.GetValue<string>();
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

        public void Open(Uri uri)
        {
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
