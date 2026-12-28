using System.Globalization;
using System.Text.Json.Nodes;

namespace Bam.Desk
{
    /// <summary>
    /// The console-independent actions behind <c>bam desk</c>'s lane commands (bamtk#450): a session posts and reads for
    /// its own lane through the desk's signed lane API. Each write carries the version last read (0 to create) and
    /// fails, naming the desk's current version, unless the desk saved it. Reads that ask "what's new since" keep the
    /// desk's epoch and revision together, per level and key, and start again from revision 0 when the epoch changes.
    /// </summary>
    public sealed class DeskLaneCommands
    {
        /// <summary>The cursor name of <see cref="AnswersAsync"/>.</summary>
        public const string AnswersRead = "answers";

        /// <summary>The cursor name of <see cref="InboxAsync"/>.</summary>
        public const string InboxRead = "inbox";

        /// <summary>The record lists <c>GET mine</c> carries, in the order they're printed; <c>board</c> follows them.</summary>
        public static readonly IReadOnlyList<string> MineKinds = new[] { "status", "reminders", "guides", "questions" };

        /// <summary>Makes the commands.</summary>
        /// <param name="api">The signed client.</param>
        /// <param name="place">Where this level's cursors are kept.</param>
        /// <param name="output">Where records are printed.</param>
        /// <param name="info">Where the lines about what happened are printed.</param>
        public DeskLaneCommands(DeskApi api, DeskPlace place, TextWriter output, TextWriter info)
        {
            Api = api ?? throw new ArgumentNullException(nameof(api));
            Place = place ?? throw new ArgumentNullException(nameof(place));
            Output = output ?? throw new ArgumentNullException(nameof(output));
            Info = info ?? throw new ArgumentNullException(nameof(info));
            if (!string.Equals(place.Level, api.Signer.Level, StringComparison.Ordinal))
            {
                throw new ArgumentException($"The key is for {api.Signer.Level} and the settings for {place.Level}: a key signs only at its own level.");
            }
        }

        /// <summary>The signed client.</summary>
        public DeskApi Api { get; }

        /// <summary>Where this level's cursors are kept.</summary>
        public DeskPlace Place { get; }

        /// <summary>Where records are printed.</summary>
        public TextWriter Output { get; }

        /// <summary>Where the lines about what happened are printed.</summary>
        public TextWriter Info { get; }

        /// <summary>Prints the level, lane, key and desk the command uses. Every command starts with it.</summary>
        public void Announce()
        {
            Info.WriteLine($"Level: {Place.Level}. Lane: {Api.Signer.Lane} (key {Api.Signer.Handle}). Desk: {Api.Host.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)}.");
        }

        /// <summary>
        /// <c>GET mine</c>: the lane's own records with their versions, as <c>{epoch, revision, lane, status, reminders,
        /// guides, questions, board}</c>. The assistant may name another lane.
        /// </summary>
        /// <param name="forLane">The lane to list, for the assistant; null for the key's own.</param>
        /// <returns>The reply's text.</returns>
        public async Task<string> MineAsync(string? forLane)
        {
            string query = forLane is null ? string.Empty : "?lane=" + Uri.EscapeDataString(DeskIds.Require(forLane, "--for"));
            DeskReply reply = await Api.SendAsync(HttpMethod.Get, "mine" + query, null).ConfigureAwait(false);
            Require(reply, "mine");
            JsonNode? root = Parse(reply.Body);
            if (root is not JsonObject records)
            {
                throw new DeskRefusedException(DeskOutcome.Failed, "The desk's mine reply wasn't the JSON expected.");
            }

            Output.WriteLine($"Lane {DeskText.Line(Field(records, "lane") ?? Api.Signer.Lane)} at {DeskText.Line(Field(records, "epoch") ?? "?")}.{DeskText.Line(Field(records, "revision") ?? "?")}");
            foreach (string kind in MineKinds)
            {
                JsonArray items = records[kind] as JsonArray ?? new JsonArray();
                Output.WriteLine($"{kind}: {items.Count}");
                foreach (JsonNode? item in items)
                {
                    // Questions carry their words in "text"; every other record has a "title".
                    string label = Field(item, kind == "questions" ? "text" : "title") ?? string.Empty;
                    Output.WriteLine($"  {DeskText.Line(Field(item, "id") ?? "?")}  version {DeskText.Line(Field(item, "version") ?? "?")}  {DeskText.Line(label)}");
                }
            }

            // The lane's page has no title: what it's doing stands in for one.
            Output.WriteLine(records["board"] is JsonObject board
                ? $"board: version {DeskText.Line(Field(board, "version") ?? "?")}  {DeskText.Line(Field(board, "now") ?? string.Empty)}"
                : "board: none");

            return reply.Body;
        }

        /// <summary>Sends a write and fails unless the desk saved it.</summary>
        /// <param name="method">POST or DELETE.</param>
        /// <param name="route">The route under <c>/desk/api</c>.</param>
        /// <param name="body">The body, carrying the version last read.</param>
        /// <returns>The version the desk saved.</returns>
        /// <exception cref="DeskRefusedException">The desk didn't save it: stale, closed, forbidden, unknown and the rest.</exception>
        public Task<long> WriteAsync(HttpMethod method, string route, byte[] body)
        {
            ArgumentNullException.ThrowIfNull(body);
            return SendWriteAsync(method, route, body);
        }

        /// <summary>
        /// Removes a record: <c>DELETE &lt;kind&gt;/&lt;id&gt;?version=N</c>, the version in the query and no body, because
        /// proxies drop a DELETE's body. Fails unless the desk removed it.
        /// </summary>
        /// <param name="kind">The route's first part: <c>status</c>, <c>reminders</c>, <c>guides</c> or <c>summary</c>.</param>
        /// <param name="id">The record's id.</param>
        /// <param name="version">The version last read.</param>
        /// <returns>The version the desk gave the removal.</returns>
        /// <exception cref="DeskRefusedException">The desk didn't remove it.</exception>
        public Task<long> RemoveAsync(string kind, string id, long version)
        {
            string route = DeskIds.Require(kind, "The kind") + "/" + DeskIds.Require(id, "--id") + "?version=" + DeskArguments.Version(version).ToString(CultureInfo.InvariantCulture);
            return SendWriteAsync(HttpMethod.Delete, route, null);
        }

        private async Task<long> SendWriteAsync(HttpMethod method, string route, byte[]? body)
        {
            DeskReply reply = await Api.SendAsync(method, route, body).ConfigureAwait(false);
            Require(reply, route);
            long version = reply.Version ?? 0;
            Info.WriteLine(method == HttpMethod.Delete ? $"Removed {route}." : $"Saved {route} at version {version.ToString(CultureInfo.InvariantCulture)}.");
            Output.WriteLine(version.ToString(CultureInfo.InvariantCulture));
            return version;
        }

        /// <summary>
        /// <c>GET answers</c> since this key's cursor: prints each answer with what it can't start, then marks as picked up
        /// the answers to questions that belong to this key's own lane, and only those. The assistant marks another lane's
        /// answer with <c>picked-up</c> itself, after passing it on.
        /// </summary>
        /// <returns>The reply.</returns>
        public async Task<AnswersReply> AnswersAsync()
        {
            DeskCursorData? cursor = Place.Cursor(Api.Signer.Handle, AnswersRead);
            DeskReply reply = await Api.SendAsync(HttpMethod.Get, "answers" + DeskApi.Query(cursor), null).ConfigureAwait(false);
            Require(reply, "answers");
            AnswersReply answers = DeskJson.Read<AnswersReply>(reply.Body) ?? throw new DeskRefusedException(DeskOutcome.Failed, "The desk's answers reply wasn't the JSON expected.");
            NoteEpoch(cursor, answers.Epoch);
            IReadOnlyList<AnsweredQuestionData> list = answers.Answers ?? Array.Empty<AnsweredQuestionData>();
            if (list.Count == 0)
            {
                Info.WriteLine("No new answers.");
            }

            foreach (AnsweredQuestionData answer in list)
            {
                PrintAnswer(answer);
            }

            foreach (AnsweredQuestionData answer in list.Where(answer => answer.PickedUpAt is null && string.Equals(answer.Question.Lane, Api.Signer.Lane, StringComparison.Ordinal)))
            {
                string route = $"questions/{DeskIds.Require(answer.Question.Id, "The question's id")}/picked-up";
                DeskReply marked = await Api.SendAsync(HttpMethod.Post, route, DeskJson.Bytes(new VersionBody(answer.Question.Version))).ConfigureAwait(false);
                Info.WriteLine(marked.Outcome == DeskOutcome.Saved
                    ? $"Marked {DeskText.Line(answer.Question.Id)} picked up."
                    : $"Couldn't mark {DeskText.Line(answer.Question.Id)} picked up ({Why(marked)}). Mark it with bam desk picked-up --id={DeskText.Line(answer.Question.Id)} once you've read it again.");
            }

            Place.Keep(Api.Signer.Handle, AnswersRead, new DeskCursorData(answers.Epoch, answers.Revision));
            return answers;
        }

        /// <summary><c>GET inbox</c> since this key's cursor: the owner's notes, for the assistant's key only, each with what it can't start.</summary>
        /// <returns>The reply.</returns>
        public async Task<InboxReply> InboxAsync()
        {
            DeskCursorData? cursor = Place.Cursor(Api.Signer.Handle, InboxRead);
            DeskReply reply = await Api.SendAsync(HttpMethod.Get, "inbox" + DeskApi.Query(cursor), null).ConfigureAwait(false);
            Require(reply, "inbox");
            InboxReply inbox = DeskJson.Read<InboxReply>(reply.Body) ?? throw new DeskRefusedException(DeskOutcome.Failed, "The desk's inbox reply wasn't the JSON expected.");
            NoteEpoch(cursor, inbox.Epoch);
            IReadOnlyList<InboxMessageData> notes = inbox.Notes ?? Array.Empty<InboxMessageData>();
            if (notes.Count == 0)
            {
                Info.WriteLine("No new notes.");
            }

            foreach (InboxMessageData note in notes)
            {
                PrintNote(note);
            }

            Place.Keep(Api.Signer.Handle, InboxRead, new DeskCursorData(inbox.Epoch, inbox.Revision));
            return inbox;
        }

        /// <summary>The message for a reply that isn't a save.</summary>
        /// <param name="reply">The reply.</param>
        /// <returns>Why it wasn't saved.</returns>
        public static string Why(DeskReply reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            string version = reply.Version?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
            return reply.Outcome switch
            {
                DeskOutcome.Stale => $"it changed since you read it, or the id is taken; the desk has version {version}. Read it again (bam desk mine) and send that version",
                DeskOutcome.Closed => $"it's closed: the question is already answered, or the note's thread is full; the desk has version {version}. To ask again, use a new id and link the earlier card",
                DeskOutcome.NotAnswered => $"not answered yet: the owner hasn't answered that question, so there's nothing to pick up or record a result for; the desk has version {version}. Wait for bam desk answers to show it",
                DeskOutcome.Invalid => "the desk refused the body as malformed: it couldn't read it, or a field such as the version was missing",
                DeskOutcome.Forbidden => "this lane's key may not do that",
                DeskOutcome.Unknown => "the desk has no such record: no record has that id",
                DeskOutcome.InvalidProof => "the desk refused this key's signature. Check that the level's lanes file has the entry bam desk key show prints, and this machine's clock",
                DeskOutcome.TooLarge => "it's over the lane's size limit",
                DeskOutcome.RateLimited => $"over the lane's rate limit; try again in {(reply.RetryAfter is TimeSpan wait ? Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " seconds" : "a while")}",
                DeskOutcome.Redirected => $"the desk answered with a redirect ({reply.Status}), which isn't followed",
                _ => $"the desk answered {reply.Status}",
            };
        }

        private static void Require(DeskReply reply, string route)
        {
            if (reply.Outcome != DeskOutcome.Saved)
            {
                throw new DeskRefusedException(reply.Outcome, $"Not done: {DeskText.Line(route)}: {Why(reply)}.") { Version = reply.Version };
            }
        }

        private void NoteEpoch(DeskCursorData? cursor, string epoch)
        {
            if (cursor is not null && !string.Equals(cursor.Epoch, epoch, StringComparison.Ordinal))
            {
                Info.WriteLine($"The desk started a new epoch ({DeskText.Line(epoch)}), after a restore: this is everything from revision 0.");
            }
        }

        private void PrintAnswer(AnsweredQuestionData answer)
        {
            QuestionData question = answer.Question;
            string also = question.AlsoFor is { Count: > 0 } ? " (also for " + string.Join(", ", question.AlsoFor.Select(DeskText.Line)) + ")" : string.Empty;
            Output.WriteLine($"Answer to {DeskText.Line(question.Id)} for {DeskText.Line(question.Lane)}{also}, version {question.Version.ToString(CultureInfo.InvariantCulture)}, answered {answer.AnsweredAt.ToString("u", CultureInfo.InvariantCulture)}:");
            foreach (string line in DeskText.Lines(question.Text, "  Q: "))
            {
                Output.WriteLine(line);
            }

            foreach (QuestionOptionData option in answer.Answer.Options ?? Array.Empty<QuestionOptionData>())
            {
                Output.WriteLine($"  Chose: {DeskText.Line(option.Id)}  {DeskText.Line(option.Label)}");
            }

            foreach (string line in DeskText.Lines(answer.Answer.Notes, "  Notes: "))
            {
                Output.WriteLine(line);
            }

            if (answer.PickedUpAt is DateTimeOffset picked)
            {
                Output.WriteLine($"  Picked up {picked.ToString("u", CultureInfo.InvariantCulture)}.");
            }

            Output.WriteLine("  This answer isn't a production go.");
            foreach (string line in DeskText.CannotStartLines("  "))
            {
                Output.WriteLine(line);
            }
        }

        private void PrintNote(InboxMessageData note)
        {
            string page = string.IsNullOrEmpty(note.Page) ? string.Empty : $" from {DeskText.Line(note.Page)}";
            Output.WriteLine($"Note {DeskText.Line(note.Id)}, version {note.Version.ToString(CultureInfo.InvariantCulture)}, {DeskText.Line(note.State)}, sent {note.At.ToString("u", CultureInfo.InvariantCulture)}{page}:");
            foreach (string line in DeskText.Lines(note.Text, "  "))
            {
                Output.WriteLine(line);
            }

            PrintImages(note.Images, "  ");
            foreach (InboxEntryData entry in note.Thread ?? Array.Empty<InboxEntryData>())
            {
                Output.WriteLine($"  {DeskText.Line(entry.From)}, {entry.At.ToString("u", CultureInfo.InvariantCulture)}:");
                foreach (string line in DeskText.Lines(entry.Text, "    "))
                {
                    Output.WriteLine(line);
                }

                PrintImages(entry.Images, "    ");
            }

            foreach (string line in DeskText.CannotStartLines("  "))
            {
                Output.WriteLine(line);
            }
        }

        private void PrintImages(IReadOnlyList<DeskImageData>? images, string indent)
        {
            foreach (DeskImageData image in images ?? Array.Empty<DeskImageData>())
            {
                Output.WriteLine($"{indent}Image {DeskText.Line(image.Hash)} ({DeskText.Line(image.Type)}, {image.Bytes.ToString(CultureInfo.InvariantCulture)} bytes)");
            }
        }

        private static JsonNode? Parse(string body)
        {
            try
            {
                return JsonNode.Parse(body);
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }

        private static string? Field(JsonNode? item, string name)
        {
            return item is JsonObject record && record[name] is JsonValue value ? value.ToString() : null;
        }
    }

    /// <summary>The desk didn't do what was asked; the message says why and what to do next.</summary>
    public sealed class DeskRefusedException : InvalidOperationException
    {
        /// <summary>Makes the exception.</summary>
        /// <param name="outcome">What the desk said.</param>
        /// <param name="message">The message.</param>
        public DeskRefusedException(DeskOutcome outcome, string message) : base(message)
        {
            Outcome = outcome;
        }

        /// <summary>What the desk said.</summary>
        public DeskOutcome Outcome { get; }

        /// <summary>The version the desk named, if any.</summary>
        public long? Version { get; init; }
    }
}
