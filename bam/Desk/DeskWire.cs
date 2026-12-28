using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bam.Desk
{
    /// <summary>
    /// The JSON the desk's lane API (bam.sites#236) and <c>bam desk</c> exchange, mirrored from the bam.sites desk records
    /// and kept to what the client needs. Names are camelCase; enums travel as their names. The server owns the contract:
    /// until its routes are on dev, these shapes are provisional.
    /// </summary>
    public static class DeskJson
    {
        /// <summary>The options every desk body is written and read with.</summary>
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        };

        /// <summary>Writes a body as UTF-8 JSON.</summary>
        /// <typeparam name="T">The body's type.</typeparam>
        /// <param name="body">The body.</param>
        /// <returns>The bytes, exactly as sent and signed.</returns>
        public static byte[] Bytes<T>(T body)
        {
            return JsonSerializer.SerializeToUtf8Bytes(body, Options);
        }

        /// <summary>Reads a reply, or null when it isn't the JSON expected.</summary>
        /// <typeparam name="T">The reply's type.</typeparam>
        /// <param name="json">The reply's text.</param>
        /// <returns>The reply, or null.</returns>
        public static T? Read<T>(string? json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(json, Options);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>A link on a record.</summary>
    /// <param name="Text">What it says.</param>
    /// <param name="Href">Where it goes; the desk shows only absolute https links.</param>
    public sealed record DeskLinkData(string Text, string Href);

    /// <summary>What a card or guide step says about a script the owner runs; <see cref="Body"/> is for reading only.</summary>
    /// <param name="Host">The host it's for.</param>
    /// <param name="Shell">The shell it runs in.</param>
    /// <param name="About">What it does.</param>
    /// <param name="Expect">What the owner should see.</param>
    /// <param name="Body">The script, for reading only.</param>
    public sealed record CardScriptData(string Host, string Shell, string About, string Expect, string? Body);

    /// <summary>A body that carries only the version the writer last read: remove, withdraw, picked up.</summary>
    /// <param name="Version">0 to create, else the version last read.</param>
    public sealed record VersionBody(long Version);

    /// <summary>The body of <c>POST status/{id}</c>.</summary>
    public sealed record StatusBody(long Version, string Lane, string Section, int Rank, string Title, string? Tier, string? State, string? When,
        IReadOnlyList<DeskLinkData> Links, string? GuideId, IReadOnlyList<string> AlsoFor);

    /// <summary>The body of <c>POST reminders/{id}</c>.</summary>
    public sealed record ReminderBody(long Version, string Lane, int Rank, string Title, string? When, string? Url, string? Label, string? GuideId);

    /// <summary>One step of a guide.</summary>
    /// <param name="Text">What to do.</param>
    /// <param name="Links">Its links.</param>
    /// <param name="Script">A command for the step, if any; the owner runs it with <c>bam desk run</c> and the step's script id.</param>
    public sealed record GuideStepData(string Text, IReadOnlyList<DeskLinkData>? Links, CardScriptData? Script);

    /// <summary>The body of <c>POST guides/{id}</c>, and the shape of the file <c>guide set --file</c> reads.</summary>
    public sealed record GuideBody(long Version, string? Lane, string Title, string Why, string? When, string? Note, IReadOnlyList<GuideStepData> Steps);

    /// <summary>The body of <c>POST lane</c>.</summary>
    public sealed record LaneBody(long Version, string Lane, string Holds, string Now, IReadOnlyList<string> Queue, string? Note);

    /// <summary>The body of <c>POST summary/{id}</c>.</summary>
    public sealed record SummaryBody(long Version, int Rank, string Title, string AsOf, IReadOnlyList<string> Points, IReadOnlyList<DeskLinkData> Links);

    /// <summary>A choice on a question.</summary>
    /// <param name="Id">The option's id.</param>
    /// <param name="Label">What it says.</param>
    /// <param name="Recommended">Whether the asking lane recommends it.</param>
    /// <param name="Description">More about it, if any.</param>
    public sealed record QuestionOptionData(string Id, string Label, bool Recommended, string? Description = null);

    /// <summary>The body of <c>POST questions/{id}</c>, and the shape of the file <c>ask --file</c> reads.</summary>
    public sealed record QuestionBody(long Version, string? Lane, string Tier, string Text, IReadOnlyList<QuestionOptionData> Options, string Blocks, string Ref,
        string? Context, string? GuideId, bool AllowsMany, IReadOnlyList<string>? AlsoFor, IReadOnlyList<DeskLinkData>? Links, CardScriptData? Script, bool IsProductionApproval);

    /// <summary>The body of <c>POST questions/{id}/result</c> and <c>POST inbox/{id}/reply</c>.</summary>
    /// <param name="Version">The version last read.</param>
    /// <param name="Text">The text.</param>
    public sealed record TextBody(long Version, string Text);

    /// <summary>The body of <c>POST inbox/{id}/state</c>.</summary>
    /// <param name="Version">The version last read.</param>
    /// <param name="State"><c>seen</c> or <c>done</c>.</param>
    public sealed record StateBody(long Version, string State);

    /// <summary>The body of <c>POST checked</c>: nothing, the desk's clock sets the time.</summary>
    public sealed record CheckedBody();

    /// <summary>A write's reply: <c>200 {version}</c>, or <c>409 {error, version}</c>, or another refusal's <c>{error}</c>.</summary>
    /// <param name="Version">The new version, or the current one on a 409.</param>
    /// <param name="Error"><c>stale</c>, <c>closed</c>, <c>forbidden</c>, <c>unknown</c> or <c>invalid_proof</c>; null on success.</param>
    public sealed record DeskReplyBody(long? Version, string? Error);

    /// <summary>A question as the desk shows it to a lane.</summary>
    public sealed record QuestionData(string Id, string Lane, string Tier, string Text, IReadOnlyList<QuestionOptionData>? Options, string? Blocks, string? Ref,
        bool IsProductionApproval, string? Status, long Version, string? PostedBy, IReadOnlyList<string>? AlsoFor);

    /// <summary>The owner's choice.</summary>
    /// <param name="Options">The options chosen.</param>
    /// <param name="Notes">What the owner typed, if anything.</param>
    public sealed record AnswerChoiceData(IReadOnlyList<QuestionOptionData>? Options, string? Notes);

    /// <summary>An answered question: the version the owner answered, the answer, and what the lane has done with it.</summary>
    public sealed record AnsweredQuestionData(QuestionData Question, AnswerChoiceData Answer, DateTimeOffset AnsweredAt, DateTimeOffset? PickedUpAt, string? Result);

    /// <summary>The reply of <c>GET answers?epoch=&amp;since=</c>.</summary>
    /// <param name="Epoch">The desk's epoch; when it isn't the one sent, <see cref="Answers"/> is the full set from revision 0.</param>
    /// <param name="Revision">The revision the reply is at.</param>
    /// <param name="Answers">The answers since the cursor.</param>
    public sealed record AnswersReply(string Epoch, long Revision, IReadOnlyList<AnsweredQuestionData>? Answers);

    /// <summary>An image on a note, by hash.</summary>
    public sealed record DeskImageData(string Hash, string Type, long Bytes);

    /// <summary>One entry in a note's thread.</summary>
    public sealed record InboxEntryData(string From, string Text, IReadOnlyList<DeskImageData>? Images, DateTimeOffset At);

    /// <summary>A note the owner sent the assistant.</summary>
    public sealed record InboxMessageData(string Id, string Text, IReadOnlyList<DeskImageData>? Images, DateTimeOffset At, string State,
        IReadOnlyList<InboxEntryData>? Thread, string? Page, long Version);

    /// <summary>The reply of <c>GET inbox?epoch=&amp;since=</c>.</summary>
    /// <param name="Epoch">The desk's epoch; when it isn't the one sent, <see cref="Notes"/> is the full set from revision 0.</param>
    /// <param name="Revision">The revision the reply is at.</param>
    /// <param name="Notes">The notes since the cursor.</param>
    public sealed record InboxReply(string Epoch, long Revision, IReadOnlyList<InboxMessageData>? Notes);

    /// <summary>One server-sent event's data on <c>GET events</c>.</summary>
    /// <param name="Epoch">The epoch.</param>
    /// <param name="Revision">The revision.</param>
    /// <param name="Kind">What changed, such as <c>InboxChanged</c> or <c>QuestionAnswered</c>.</param>
    /// <param name="Id">The record that changed, if any.</param>
    public sealed record DeskEventData(string? Epoch, long Revision, string? Kind, string? Id);
}
