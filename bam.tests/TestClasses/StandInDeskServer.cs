using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bam.Encryption;
using Bam.Protocol;
using Bam.Protocol.Server;

namespace Bam.Tests.TestClasses
{
    /// <summary>
    /// A stand-in for the desk's signed lane API (bam.sites#236), for the <c>bam desk</c> tests, built from the wire
    /// contract backend-svc agreed: bam.protocol actor authentication with a token route, a <c>BAM-REQUEST-PROOF-2</c>
    /// proof on every <c>/desk/api</c> route (reads included) for this host's origin, each proof accepted once, enrollment
    /// routes answering 404, the lane taken from the key, versioned writes answering <c>200 {version}</c>,
    /// <c>409 {error:"stale"|"closed", version}</c>, <c>403</c>, <c>404</c>, <c>401</c>, <c>413</c> and <c>429</c>, reads
    /// that start again from revision 0 for a cursor from another epoch, and server-sent events with
    /// <c>id: &lt;epoch&gt;.&lt;revision&gt;</c> that resume after <c>Last-Event-ID</c>.
    /// </summary>
    internal sealed class StandInDeskServer : HttpMessageHandler
    {
        internal const string Origin = "https://desk.test";
        internal static readonly Uri Host = new Uri(Origin);

        private readonly Dictionary<string, LaneKey> _keys = new Dictionary<string, LaneKey>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly HashSet<string> _nonces = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, StoredRecord> _records = new Dictionary<string, StoredRecord>(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _removed = new Dictionary<string, long>(StringComparer.Ordinal);
        private int _serial;

        internal StandInDeskServer(string epoch = "e1")
        {
            Epoch = epoch;
        }

        /// <summary>The desk's epoch; a test changes it to play a restore.</summary>
        internal string Epoch { get; set; }

        /// <summary>The largest body a lane may send.</summary>
        internal int MaxBody { get; set; } = 32 * 1024;

        /// <summary>How many events one connection to <c>GET events</c> carries before the stream closes.</summary>
        internal int EventsPerConnection { get; set; } = int.MaxValue;

        /// <summary>A status the next <c>/desk/api</c> request is answered with after its proof is checked, such as 413 or 429.</summary>
        internal HttpStatusCode? NextStatus { get; set; }

        /// <summary>The Retry-After a 429 carries.</summary>
        internal int RetryAfterSeconds { get; set; } = 7;

        /// <summary>Whether a note's thread is full, so a reply is closed.</summary>
        internal bool ThreadFull { get; set; }

        internal List<SeenRequest> Requests { get; } = new List<SeenRequest>();

        internal List<string?> LastEventIds { get; } = new List<string?>();

        internal List<string> PickedUp { get; } = new List<string>();

        internal int Checked { get; private set; }

        /// <summary>DELETE requests that carried a body, which a proxy would have dropped.</summary>
        internal int DeleteBodies { get; private set; }

        internal List<Answered> Answers { get; } = new List<Answered>();

        internal List<Note> Notes { get; } = new List<Note>();

        internal List<StreamedEvent> Events { get; } = new List<StreamedEvent>();

        internal IReadOnlyDictionary<string, StoredRecord> Records => _records;

        /// <summary>How many server tokens the token route has issued.</summary>
        internal int TokensIssued { get; private set; }

        /// <summary>
        /// Runs when <c>GET events</c> arrives, before the stream's starting point is worked out: a test adds a change
        /// here to play one made between a read and the stream opening.
        /// </summary>
        internal Action<StandInDeskServer>? OnEventsRequested { get; set; }

        /// <summary>Plays a site restart: the in-memory token key changes, so every token issued before is refused with 401.</summary>
        internal void RotateTokenKey()
        {
            _tokens.Clear();
        }

        /// <summary>Adds a key to the lanes file.</summary>
        internal void Admit(string handle, string lane, string publicPem)
        {
            _keys[handle] = new LaneKey(lane, new EccPublicKey(publicPem));
        }

        /// <summary>Removes a key from the lanes file and forgets its tokens.</summary>
        internal void Remove(string handle)
        {
            _keys.Remove(handle);
            foreach (string token in _tokens.Where(pair => pair.Value == handle).Select(pair => pair.Key).ToList())
            {
                _tokens.Remove(token);
            }
        }

        /// <summary>Stores a question, as if the lane had asked it.</summary>
        internal void PutQuestion(string id, string lane, long version, bool answered)
        {
            _records["questions/" + id] = new StoredRecord(lane, version, answered, new JsonObject { ["text"] = "Ship " + id + "?" }.ToJsonString());
        }

        internal string Answer(string id, string lane, long version, long revision, params string[] alsoFor)
        {
            PutQuestion(id, lane, version, true);
            Answers.Add(new Answered(revision, new JsonObject
            {
                ["question"] = new JsonObject
                {
                    ["id"] = id, ["lane"] = lane, ["tier"] = "P2", ["text"] = "Ship " + id + "?", ["version"] = version,
                    ["isProductionApproval"] = false, ["alsoFor"] = new JsonArray(alsoFor.Select(item => (JsonNode)JsonValue.Create(item)!).ToArray()),
                    ["options"] = new JsonArray(new JsonObject { ["id"] = "a", ["label"] = "Approve", ["recommended"] = true }),
                },
                ["answer"] = new JsonObject { ["options"] = new JsonArray(new JsonObject { ["id"] = "a", ["label"] = "Approve", ["recommended"] = true }), ["notes"] = "go ahead" },
                ["answeredAt"] = "2026-12-27T10:00:00+00:00",
            }));
            return id;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[] body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            string path = request.RequestUri!.AbsolutePath;
            string query = request.RequestUri.Query;
            if (path == "/actor/token")
            {
                return Token(body);
            }

            if (path.StartsWith("/actor/", StringComparison.Ordinal) || !path.StartsWith("/desk/api/", StringComparison.Ordinal))
            {
                // Enrollment is never mapped on the desk.
                return Reply(HttpStatusCode.NotFound, new JsonObject { ["error"] = "unknown" });
            }

            string? caller = Caller(request, body, out string? refusal);
            Requests.Add(new SeenRequest(request.Method.Method, path + query, caller, refusal, Header(request, CanonicalRequest.ProofVersionHeader)));
            if (caller is null)
            {
                return Reply(HttpStatusCode.Unauthorized, new JsonObject { ["error"] = "invalid_proof" });
            }

            LaneKey key = _keys[caller];
            if (body.Length > MaxBody)
            {
                return new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge);
            }

            if (NextStatus is HttpStatusCode forced)
            {
                NextStatus = null;
                HttpResponseMessage reply = new HttpResponseMessage(forced) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                if (forced == HttpStatusCode.TooManyRequests)
                {
                    reply.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(RetryAfterSeconds));
                }

                return reply;
            }

            string route = path.Substring("/desk/api/".Length);
            Dictionary<string, string> parameters = Query(query);
            return route switch
            {
                "mine" => Mine(key, parameters),
                "answers" => AnswersSince(key, parameters),
                "inbox" => key.IsAssistant ? NotesSince(parameters) : Forbidden(),
                "events" => Stream(request, parameters),
                "checked" => Check(key),
                _ => Write(request.Method, route, key, body, parameters),
            };
        }

        private HttpResponseMessage Token(byte[] body)
        {
            JsonNode? request = JsonNode.Parse(body);
            string? clientToken = request?["clientToken"]?.GetValue<string>() ?? request?["ClientToken"]?.GetValue<string>();
            if (clientToken is null)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            BamJwtToken decoded = BamJwtToken.Decode(clientToken);
            if (!_keys.TryGetValue(decoded.ActorHandle, out LaneKey? key) || !BamJwtToken.Verify(clientToken, key.PublicKey.Value) || decoded.Audience != Origin)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            string token = "server-" + Interlocked.Increment(ref _serial);
            _tokens[token] = decoded.ActorHandle;
            TokensIssued++;
            return Reply(HttpStatusCode.OK, new JsonObject { ["token"] = token, ["expiresUtc"] = DateTimeOffset.UtcNow.AddMinutes(10).ToString("O") });
        }

        // The handle that signed the request, or null with why the proof was refused.
        private string? Caller(HttpRequestMessage request, byte[] body, out string? refusal)
        {
            string? token = request.Headers.Authorization?.Parameter;
            string? signature = Header(request, Bam.Web.Headers.BodySignature);
            string? timestamp = Header(request, CanonicalRequest.TimestampHeader);
            string? nonce = Header(request, CanonicalRequest.NonceHeader);
            string? version = Header(request, CanonicalRequest.ProofVersionHeader);
            if (token is null || signature is null || timestamp is null || nonce is null)
            {
                refusal = "missing";
                return null;
            }

            if (version != "2")
            {
                refusal = "version";
                return null;
            }

            if (!_tokens.TryGetValue(token, out string? handle) || !_keys.TryGetValue(handle, out LaneKey? key))
            {
                refusal = "token";
                return null;
            }

            string canonical = CanonicalRequest.Compose(2, Origin, request.Method.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query,
                long.Parse(timestamp, CultureInfo.InvariantCulture), nonce, CanonicalRequest.BodyDigest(body));
            Signature signed = new Signature { SignatureBytes = Convert.FromBase64String(signature), Data = canonical, Algorithm = CanonicalRequest.DefaultAlgorithm };
            if (!new EccSignatureProvider().VerifySignature(signed, key.PublicKey).Success)
            {
                refusal = "signature";
                return null;
            }

            if (!_nonces.Add(nonce))
            {
                refusal = "repeated";
                return null;
            }

            refusal = null;
            return handle;
        }

        private HttpResponseMessage Write(HttpMethod method, string route, LaneKey key, byte[] body, Dictionary<string, string> parameters)
        {
            JsonObject? json = null;
            long version;
            if (method == HttpMethod.Delete)
            {
                // A DELETE carries its version in the query, and has no body: proxies drop a DELETE's body.
                DeleteBodies += body.Length > 0 ? 1 : 0;
                if (!parameters.TryGetValue("version", out string? given) || !long.TryParse(given, NumberStyles.None, CultureInfo.InvariantCulture, out version))
                {
                    return Invalid();
                }
            }
            else
            {
                // A body the desk can't read, or one without a version, is 400 {error:"invalid"}.
                try
                {
                    json = JsonNode.Parse(body) as JsonObject;
                    if (json?["version"] is not JsonValue given || !given.TryGetValue(out version) || version < 0)
                    {
                        return Invalid();
                    }
                }
                catch (Exception unreadable) when (unreadable is JsonException or InvalidOperationException or FormatException)
                {
                    return Invalid();
                }
            }

            string[] parts = route.Split('/');
            if (parts.Length == 3 && parts[0] == "questions")
            {
                return QuestionAction(parts[1], parts[2], key, version, json);
            }

            if (parts.Length == 3 && parts[0] == "inbox")
            {
                if (!key.IsAssistant)
                {
                    return Forbidden();
                }

                Note? note = Notes.FirstOrDefault(item => item.Id == parts[1]);
                if (note is null)
                {
                    return Reply(HttpStatusCode.NotFound, new JsonObject { ["error"] = "unknown" });
                }

                if (note.Version != version)
                {
                    return Conflict("stale", note.Version);
                }

                if (parts[2] == "reply" && ThreadFull)
                {
                    return Conflict("closed", note.Version);
                }

                note.Version++;
                return Saved(note.Version);
            }

            string id = parts[0] == "lane" ? key.Lane : (parts.Length == 2 ? parts[1] : string.Empty);
            string kind = parts[0];
            if (!new[] { "status", "reminders", "guides", "summary", "lane", "questions" }.Contains(kind) || id.Length == 0)
            {
                return Reply(HttpStatusCode.NotFound, new JsonObject { ["error"] = "unknown" });
            }

            if (kind == "summary" && !key.IsAssistant)
            {
                return Forbidden();
            }

            string recordKey = kind + "/" + id;
            _records.TryGetValue(recordKey, out StoredRecord? existing);
            string owner = json?["lane"]?.GetValue<string>() ?? key.Lane;
            if ((owner != key.Lane && !key.IsAssistant) || (existing is not null && existing.Lane != key.Lane && !key.IsAssistant))
            {
                return Forbidden();
            }

            if (method == HttpMethod.Delete)
            {
                if (existing is null)
                {
                    return Reply(HttpStatusCode.NotFound, new JsonObject { ["error"] = "unknown" });
                }

                if (existing.Version != version)
                {
                    return Conflict("stale", existing.Version);
                }

                // The removal takes the next version, and a record made again at that id continues from it.
                _records.Remove(recordKey);
                _removed[recordKey] = existing.Version + 1;
                return Saved(existing.Version + 1);
            }

            if (existing is not null && existing.Closed)
            {
                return Conflict("closed", existing.Version);
            }

            long current = existing?.Version ?? (_removed.TryGetValue(recordKey, out long removedAt) ? removedAt : 0);
            if (version != current)
            {
                return Conflict("stale", current);
            }

            _removed.Remove(recordKey);
            _records[recordKey] = new StoredRecord(existing?.Lane ?? owner, current + 1, false, json?.ToJsonString() ?? "{}");
            return Saved(current + 1);
        }

        private HttpResponseMessage QuestionAction(string id, string action, LaneKey key, long version, JsonObject? json)
        {
            if (!_records.TryGetValue("questions/" + id, out StoredRecord? question))
            {
                return Reply(HttpStatusCode.NotFound, new JsonObject { ["error"] = "unknown" });
            }

            if (question.Lane != key.Lane && !key.IsAssistant)
            {
                return Forbidden();
            }

            if (question.Version != version)
            {
                return Conflict("stale", question.Version);
            }

            if (action == "withdraw" && question.Closed)
            {
                return Conflict("closed", question.Version);
            }

            if (action is "picked-up" or "result" && !question.Closed)
            {
                // There's no answer to pick up or record a result for. 404 is only for an id that doesn't exist.
                return Conflict("not_answered", question.Version);
            }

            if (action == "picked-up")
            {
                PickedUp.Add(id);
            }

            _records["questions/" + id] = question with { Version = question.Version + 1 };
            return Saved(question.Version + 1);
        }

        private HttpResponseMessage Mine(LaneKey key, Dictionary<string, string> parameters)
        {
            // {epoch, revision, lane, status, reminders, guides, questions, board}, as backend-svc gave it for bam.sites#236.
            string lane = parameters.TryGetValue("lane", out string? named) && key.IsAssistant ? named : key.Lane;
            JsonObject mine = new JsonObject { ["epoch"] = Epoch, ["revision"] = Revision(), ["lane"] = lane };
            foreach (string kind in new[] { "status", "reminders", "guides", "questions" })
            {
                // Full records, as backend-svc sends them: questions carry "text", the rest "title".
                mine[kind] = new JsonArray(_records.Where(pair => pair.Value.Lane == lane && pair.Key.StartsWith(kind + "/", StringComparison.Ordinal)).Select(pair => (JsonNode)FullRecord(pair.Key, pair.Value)).ToArray());
            }

            mine["board"] = _records.TryGetValue("lane/" + lane, out StoredRecord? board)
                ? new JsonObject { ["lane"] = lane, ["version"] = board.Version, ["now"] = JsonNode.Parse(board.Json)?["now"]?.GetValue<string>() }
                : null;
            return Reply(HttpStatusCode.OK, mine);
        }

        private static JsonObject FullRecord(string key, StoredRecord stored)
        {
            JsonObject record = JsonNode.Parse(stored.Json) as JsonObject ?? new JsonObject();
            record["id"] = key.Split('/')[1];
            record["version"] = stored.Version;
            return record;
        }

        private HttpResponseMessage AnswersSince(LaneKey key, Dictionary<string, string> parameters)
        {
            long since = Since(parameters);
            JsonArray list = new JsonArray(Answers
                .Where(answer => answer.Revision > since)
                .Where(answer => key.IsAssistant || LaneOf(answer.Data) == key.Lane || (answer.Data["question"]!["alsoFor"] as JsonArray)!.Any(item => item!.GetValue<string>() == key.Lane))
                .Select(answer => answer.Data.DeepClone()).ToArray());
            return Reply(HttpStatusCode.OK, new JsonObject { ["epoch"] = Epoch, ["revision"] = Revision(), ["answers"] = list });
        }

        private HttpResponseMessage NotesSince(Dictionary<string, string> parameters)
        {
            long since = Since(parameters);
            JsonArray list = new JsonArray(Notes.Where(note => note.Revision > since).Select(note => (JsonNode)new JsonObject
            {
                ["id"] = note.Id, ["text"] = note.Text, ["at"] = "2026-12-27T09:00:00+00:00", ["state"] = "new", ["version"] = note.Version,
                ["images"] = new JsonArray(new JsonObject { ["hash"] = "ab12", ["type"] = "image/png", ["bytes"] = 10 }),
                ["thread"] = new JsonArray(new JsonObject { ["from"] = "assistant", ["text"] = "On it.", ["at"] = "2026-12-27T09:05:00+00:00" }),
            }).ToArray());
            return Reply(HttpStatusCode.OK, new JsonObject { ["epoch"] = Epoch, ["revision"] = Revision(), ["notes"] = list });
        }

        private HttpResponseMessage Stream(HttpRequestMessage request, Dictionary<string, string> parameters)
        {
            OnEventsRequested?.Invoke(this);
            string? lastEventId = Header(request, "Last-Event-ID");
            LastEventIds.Add(lastEventId);
            long since = 0;
            int dot = lastEventId?.LastIndexOf('.') ?? -1;
            if (lastEventId is not null && dot > 0 && lastEventId.Substring(0, dot) == Epoch)
            {
                since = long.Parse(lastEventId.Substring(dot + 1), CultureInfo.InvariantCulture);
            }
            else if (lastEventId is null)
            {
                // With no Last-Event-ID and no ?epoch=&since=, the stream starts from now.
                since = parameters.ContainsKey("epoch") || parameters.ContainsKey("since") ? Since(parameters) : Revision();
            }

            StringBuilder stream = new StringBuilder(": connected\n\n");
            foreach (StreamedEvent sent in Events.Where(item => item.Epoch == Epoch && item.Revision > since).Take(EventsPerConnection))
            {
                stream.Append("id: ").Append(sent.Epoch).Append('.').Append(sent.Revision.ToString(CultureInfo.InvariantCulture)).Append('\n');
                stream.Append("event: ").Append(sent.Kind).Append('\n');
                stream.Append("data: ").Append(new JsonObject { ["epoch"] = sent.Epoch, ["revision"] = sent.Revision, ["kind"] = sent.Kind, ["id"] = sent.Id }.ToJsonString()).Append("\n\n");
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream.ToString(), Encoding.UTF8, "text/event-stream") };
        }

        private HttpResponseMessage Check(LaneKey key)
        {
            if (!key.IsAssistant)
            {
                return Forbidden();
            }

            Checked++;
            return Reply(HttpStatusCode.OK, new JsonObject { ["checkedAt"] = DateTimeOffset.UtcNow.ToString("O") });
        }

        private long Since(Dictionary<string, string> parameters)
        {
            // A cursor from another epoch, or none, reads everything from revision 0.
            return parameters.TryGetValue("epoch", out string? epoch) && epoch == Epoch && parameters.TryGetValue("since", out string? since)
                ? long.Parse(since, CultureInfo.InvariantCulture)
                : 0;
        }

        private long Revision()
        {
            return Answers.Select(answer => answer.Revision).Concat(Notes.Select(note => note.Revision)).Concat(Events.Where(item => item.Epoch == Epoch).Select(item => item.Revision)).DefaultIfEmpty(0).Max();
        }

        private static string LaneOf(JsonObject answer) => answer["question"]!["lane"]!.GetValue<string>();

        private static Dictionary<string, string> Query(string query)
        {
            return query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2))
                .ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : string.Empty);
        }

        private static string? Header(HttpRequestMessage request, string name)
        {
            return request.Headers.TryGetValues(name, out IEnumerable<string>? values) ? values.First() : null;
        }

        private static HttpResponseMessage Saved(long version) => Reply(HttpStatusCode.OK, new JsonObject { ["version"] = version });

        private static HttpResponseMessage Conflict(string error, long version) => Reply(HttpStatusCode.Conflict, new JsonObject { ["error"] = error, ["version"] = version });

        private static HttpResponseMessage Invalid() => Reply(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "invalid" });

        private static HttpResponseMessage Forbidden() => Reply(HttpStatusCode.Forbidden, new JsonObject { ["error"] = "forbidden" });

        private static HttpResponseMessage Reply(HttpStatusCode status, JsonObject body)
        {
            return new HttpResponseMessage(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        }

        internal sealed record LaneKey(string Lane, EccPublicKey PublicKey)
        {
            internal bool IsAssistant => Lane == "assistant";
        }

        internal sealed record StoredRecord(string Lane, long Version, bool Closed, string Json);

        internal sealed record SeenRequest(string Method, string Target, string? Handle, string? Refusal, string? ProofVersion);

        internal sealed record Answered(long Revision, JsonObject Data);

        internal sealed class Note
        {
            internal Note(string id, string text, long revision)
            {
                Id = id;
                Text = text;
                Revision = revision;
            }

            internal string Id { get; }

            internal string Text { get; }

            internal long Revision { get; }

            internal long Version { get; set; } = 1;
        }

        internal sealed record StreamedEvent(string Epoch, long Revision, string Kind, string? Id);
    }
}
