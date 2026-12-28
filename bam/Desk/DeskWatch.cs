using System.Globalization;
using System.Net;
using System.Text;

namespace Bam.Desk
{
    /// <summary>
    /// <c>bam desk watch</c>: follows the desk's signed event stream (<c>GET events</c>, server-sent events whose ids are
    /// <c>&lt;epoch&gt;.&lt;revision&gt;</c>), prints each event, reads the new answers (and, for the assistant, the new
    /// notes) as they come, and keeps its place. When the stream drops it connects again and resumes with
    /// <c>Last-Event-ID</c> from the last event it kept. With no place kept yet it reads first (answers, and the inbox for
    /// the assistant) and opens the stream with <c>Last-Event-ID</c> set to the place that read gave, because the desk
    /// streams from now when asked with no place. An event from a new epoch is taken whatever its revision, because
    /// after a restore the revisions start over.
    /// </summary>
    public sealed class DeskWatch
    {
        /// <summary>The cursor name the stream's place is kept under.</summary>
        public const string EventsRead = "events";

        /// <summary>Makes the watch.</summary>
        /// <param name="commands">The lane commands, whose client, place and writers it uses.</param>
        public DeskWatch(DeskLaneCommands commands)
        {
            Commands = commands ?? throw new ArgumentNullException(nameof(commands));
        }

        /// <summary>The lane commands.</summary>
        public DeskLaneCommands Commands { get; }

        /// <summary>How many times to connect before stopping; 0 to keep going until cancelled. Tests set it.</summary>
        public int MaxConnections { get; init; }

        /// <summary>How long to wait before connecting again after a drop.</summary>
        public TimeSpan Backoff { get; init; } = TimeSpan.FromSeconds(3);

        /// <summary>The longest wait between connections.</summary>
        public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromMinutes(1);

        /// <summary>How the watch waits; tests replace it so nothing sleeps.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (wait, token) => Task.Delay(wait, token);

        /// <summary>Follows the stream until cancelled, or until <see cref="MaxConnections"/> is reached.</summary>
        /// <param name="cancellationToken">Stops the watch.</param>
        /// <returns>The events it kept, in order.</returns>
        /// <exception cref="DeskRefusedException">The desk refused the key (401), the lane (403) or the route (404): connecting again wouldn't help.</exception>
        public async Task<IReadOnlyList<DeskEventData>> RunAsync(CancellationToken cancellationToken)
        {
            DeskApi api = Commands.Api;
            TextWriter info = Commands.Info;
            List<DeskEventData> kept = new List<DeskEventData>();
            DeskCursorData? cursor = Commands.Place.Cursor(api.Signer.Handle, EventsRead);
            int connections = 0;
            TimeSpan wait = Backoff;
            info.WriteLine(cursor is null ? "Watching: reading what's there first." : $"Watching from {Id(cursor)}.");
            while (!cancellationToken.IsCancellationRequested && (MaxConnections == 0 || connections < MaxConnections))
            {
                connections++;
                TimeSpan? retryAfter = null;
                try
                {
                    if (cursor is null)
                    {
                        // The desk streams from now when asked with no place, so a change made between a read and the stream
                        // opening would be lost. Read first, and open the stream from the place that read gave.
                        cursor = await ReadFirstAsync().ConfigureAwait(false);
                        Commands.Place.Keep(api.Signer.Handle, EventsRead, cursor);
                        info.WriteLine($"Read up to {Id(cursor)}; following from there.");
                    }

                    using HttpResponseMessage response = await api.OpenEventsAsync(cursor, cursor is null ? null : Id(cursor), cancellationToken).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.OK)
                    {
                        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        DeskReply reply = DeskReply.From(response, text);
                        if (reply.Outcome is DeskOutcome.InvalidProof or DeskOutcome.Forbidden or DeskOutcome.Unknown or DeskOutcome.Redirected)
                        {
                            throw new DeskRefusedException(reply.Outcome, $"The desk won't stream events to this key: {DeskLaneCommands.Why(reply)}.");
                        }

                        retryAfter = reply.RetryAfter;
                        info.WriteLine($"The desk answered {reply.Status}: {DeskLaneCommands.Why(reply)}.");
                    }
                    else
                    {
                        wait = Backoff;
                        info.WriteLine("Connected.");
                        if (api.Signer.IsAssistant)
                        {
                            await MarkCheckedAsync().ConfigureAwait(false);
                        }

                        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                        using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
                        await foreach (ServerSentEvent sent in ServerSentEvents.ReadAsync(reader, cancellationToken).ConfigureAwait(false))
                        {
                            cursor = await TakeAsync(sent, cursor, kept).ConfigureAwait(false);
                        }

                        info.WriteLine(cursor is null ? "The stream closed." : $"The stream closed; resuming from {Id(cursor)}.");
                    }
                }
                catch (Exception dropped) when (dropped is HttpRequestException or IOException && !cancellationToken.IsCancellationRequested)
                {
                    info.WriteLine($"Lost the desk ({DeskText.Line(dropped.Message)}).");
                }
                catch (DeskRefusedException refused) when (refused.Outcome is DeskOutcome.RateLimited or DeskOutcome.Failed && !cancellationToken.IsCancellationRequested)
                {
                    // The first read failed for a reason connecting again can fix.
                    info.WriteLine(refused.Message);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (cancellationToken.IsCancellationRequested || (MaxConnections != 0 && connections >= MaxConnections))
                {
                    break;
                }

                TimeSpan pause = retryAfter ?? wait;
                info.WriteLine($"Connecting again in {Math.Ceiling(pause.TotalSeconds).ToString(CultureInfo.InvariantCulture)} seconds.");
                try
                {
                    await Delay(pause, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                wait = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, wait.Ticks * 2));
            }

            return kept;
        }

        /// <summary>Reads an event id, <c>&lt;epoch&gt;.&lt;revision&gt;</c>; the epoch may itself hold dots, the revision can't.</summary>
        /// <param name="id">The id.</param>
        /// <returns>The cursor, or null when it isn't one.</returns>
        public static DeskCursorData? ParseId(string? id)
        {
            int dot = id?.LastIndexOf('.') ?? -1;
            if (id is null || dot <= 0 || !long.TryParse(id.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long revision))
            {
                return null;
            }

            return new DeskCursorData(id.Substring(0, dot), revision);
        }

        /// <summary>
        /// Reads before the first connection: the assistant's new notes, then the new answers, printing them as the reads
        /// always do. The place kept is the lower of the reads' revisions, so nothing between them is skipped.
        /// </summary>
        private async Task<DeskCursorData> ReadFirstAsync()
        {
            DeskCursorData? lowest = null;
            if (Commands.Api.Signer.IsAssistant)
            {
                InboxReply inbox = await Commands.InboxAsync().ConfigureAwait(false);
                lowest = new DeskCursorData(inbox.Epoch, inbox.Revision);
            }

            AnswersReply answers = await Commands.AnswersAsync().ConfigureAwait(false);
            DeskCursorData read = new DeskCursorData(answers.Epoch, answers.Revision);
            if (lowest is null || !string.Equals(lowest.Epoch, read.Epoch, StringComparison.Ordinal) || read.Revision < lowest.Revision)
            {
                // A different epoch between the two reads means a restore: the later read's place is the one that holds.
                lowest = read;
            }

            return lowest;
        }

        private static string Id(DeskCursorData cursor)
        {
            return cursor.Epoch + "." + cursor.Revision.ToString(CultureInfo.InvariantCulture);
        }

        private async Task<DeskCursorData?> TakeAsync(ServerSentEvent sent, DeskCursorData? cursor, List<DeskEventData> kept)
        {
            DeskCursorData? at = ParseId(sent.Id);
            if (at is null)
            {
                // A keep-alive, or an event with no id: nothing to resume from.
                return cursor;
            }

            bool newEpoch = cursor is not null && !string.Equals(cursor.Epoch, at.Epoch, StringComparison.Ordinal);
            if (!newEpoch && cursor is not null && at.Revision <= cursor.Revision)
            {
                // Already kept: a resend after a reconnect.
                return cursor;
            }

            if (newEpoch)
            {
                Commands.Info.WriteLine($"The desk started a new epoch ({DeskText.Line(at.Epoch)}), after a restore: reading everything again.");
            }

            DeskEventData data = DeskJson.Read<DeskEventData>(sent.Data) ?? new DeskEventData(at.Epoch, at.Revision, sent.Event, null);
            DeskEventData taken = data with { Epoch = at.Epoch, Revision = at.Revision, Kind = data.Kind ?? sent.Event };
            kept.Add(taken);
            string id = string.IsNullOrEmpty(taken.Id) ? string.Empty : " " + DeskText.Line(taken.Id);
            Commands.Output.WriteLine($"{DeskText.Line(sent.Id)} {DeskText.Line(taken.Kind ?? "event")}{id}");
            await ReactAsync(taken.Kind, newEpoch).ConfigureAwait(false);
            Commands.Place.Keep(Commands.Api.Signer.Handle, EventsRead, at);
            return at;
        }

        private async Task ReactAsync(string? kind, bool newEpoch)
        {
            bool resync = newEpoch || string.Equals(kind, "Resync", StringComparison.OrdinalIgnoreCase);
            try
            {
                if (Commands.Api.Signer.IsAssistant && (resync || string.Equals(kind, "InboxChanged", StringComparison.OrdinalIgnoreCase)))
                {
                    await Commands.InboxAsync().ConfigureAwait(false);
                }

                if (resync || (kind?.Contains("Answer", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    await Commands.AnswersAsync().ConfigureAwait(false);
                }
            }
            catch (DeskRefusedException refused)
            {
                Commands.Info.WriteLine(refused.Message);
            }
        }

        private async Task MarkCheckedAsync()
        {
            DeskReply reply = await Commands.Api.SendAsync(HttpMethod.Post, "checked", null).ConfigureAwait(false);
            if (reply.Outcome != DeskOutcome.Saved)
            {
                Commands.Info.WriteLine($"Couldn't tell the desk the assistant checked: {DeskLaneCommands.Why(reply)}.");
            }
        }
    }

    /// <summary>One server-sent event.</summary>
    /// <param name="Id">Its <c>id</c>, if it had one.</param>
    /// <param name="Event">Its <c>event</c> name, if it had one.</param>
    /// <param name="Data">Its <c>data</c> lines, joined with newlines.</param>
    public sealed record ServerSentEvent(string? Id, string? Event, string Data);

    /// <summary>Reads a <c>text/event-stream</c> (HTML Living Standard 9.2.6), event by event.</summary>
    public static class ServerSentEvents
    {
        /// <summary>The longest line read; a longer one ends the stream, so a hostile server can't fill memory.</summary>
        public const int MaxLine = 64 * 1024;

        /// <summary>Reads events until the stream ends.</summary>
        /// <param name="reader">The stream's text.</param>
        /// <param name="cancellationToken">Stops reading.</param>
        /// <returns>The events, as they arrive.</returns>
        public static async IAsyncEnumerable<ServerSentEvent> ReadAsync(TextReader reader, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(reader);
            string? id = null;
            string? name = null;
            StringBuilder data = new StringBuilder();
            bool any = false;
            while (true)
            {
                string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null || line.Length > MaxLine)
                {
                    yield break;
                }

                if (line.Length == 0)
                {
                    if (any)
                    {
                        yield return new ServerSentEvent(id, name, data.ToString());
                    }

                    id = null;
                    name = null;
                    data.Clear();
                    any = false;
                    continue;
                }

                if (line[0] == ':')
                {
                    continue;
                }

                int colon = line.IndexOf(':');
                string field = colon < 0 ? line : line.Substring(0, colon);
                string value = colon < 0 ? string.Empty : line.Substring(colon + 1);
                if (value.StartsWith(' '))
                {
                    value = value.Substring(1);
                }

                switch (field)
                {
                    case "id":
                        id = value.Contains('\0') ? id : value;
                        any = true;
                        break;
                    case "event":
                        name = value;
                        any = true;
                        break;
                    case "data":
                        if (data.Length > 0)
                        {
                            data.Append('\n');
                        }

                        data.Append(value);
                        any = true;
                        break;
                }
            }
        }
    }
}
