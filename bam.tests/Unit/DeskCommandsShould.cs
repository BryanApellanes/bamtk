using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Bam.Command;
using Bam.Console;
using Bam.Desk;
using Bam.DependencyInjection;
using Bam.Encryption;
using Bam.Protocol;
using Bam.Services;
using Bam.Shell;
using Bam.Test;
using Bam.Tests.TestClasses;

namespace Bam.Tests.Unit
{
    /// <summary>
    /// <c>bam desk</c>'s lane commands against a stand-in desk host that checks every proof (bamtk#450). The desk's real
    /// routes are bam.sites#236; the stand-in follows the wire contract backend-svc agreed.
    /// </summary>
    [UnitTestMenu("bam desk lane commands should")]
    public class DeskCommandsShould : UnitTestMenuContainer
    {
        public DeskCommandsShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
        {
        }

        [UnitTest(RunSynchronously = true)]
        public void SignEveryRequestReadsIncludedAsVersion2ForTheDesksOrigin()
        {
            When.A<DeskScenario>("signs mine, answers, inbox, a write and the event stream with the lane's key, as BAM-REQUEST-PROOF-2 for the desk's origin, and never touches an enrollment route", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    using DeskWorld assistant = client.Another("assistant");
                    client.Run(commands => commands.MineAsync(null));
                    client.Run(commands => commands.AnswersAsync());
                    client.Run(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", DeskJson.Bytes(new StatusBody(0, "client", "progress", 0, "Hi", null, null, null, Array.Empty<DeskLinkData>(), null, Array.Empty<string>()))));
                    assistant.Run(commands => commands.InboxAsync());
                    assistant.Run(commands => new DeskWatch(commands) { MaxConnections = 1 }.RunAsync(CancellationToken.None));
                    List<StandInDeskServer.SeenRequest> seen = client.Server.Requests;
                    return new SignedOutcome(seen.Count, seen.Count(request => request.Handle is not null), seen.All(request => request.ProofVersion == "2"),
                        seen.Select(request => request.Target.Split('?')[0]).Distinct().OrderBy(target => target).ToList());
                })
                .TheTest
                .ShouldPass<SignedOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"six or more requests reached the desk ({outcome.Requests})", outcome.Requests >= 6);
                    because.ItsTrue($"every one carried a proof the desk accepted ({outcome.Accepted} of {outcome.Requests})", outcome.Accepted == outcome.Requests);
                    because.ItsTrue("every proof was version 2", outcome.AllVersion2);
                    because.ItsTrue($"reads were signed too ({string.Join(", ", outcome.Targets)})", outcome.Targets.Contains("/desk/api/mine") && outcome.Targets.Contains("/desk/api/answers") && outcome.Targets.Contains("/desk/api/inbox") && outcome.Targets.Contains("/desk/api/events"));
                    because.ItsTrue("nothing went to an enrollment route", outcome.Targets.All(target => target.StartsWith("/desk/api/", StringComparison.Ordinal)));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void HaveAStandInThatRefusesWhatTheDeskRefuses()
        {
            When.A<DeskScenario>("the stand-in refuses a missing signature, a version 1 proof, a proof for another host and a repeated proof with 401, and answers 404 on enrollment routes", (scenario) =>
                {
                    using DeskWorld world = new DeskWorld("client");
                    string token = world.ServerToken();
                    HttpClient raw = new HttpClient(world.Server, false);
                    Uri mine = new Uri(StandInDeskServer.Host, "/desk/api/mine");
                    HttpStatusCode missing = Send(raw, Request(mine, token, null));
                    HttpStatusCode version1 = Send(raw, Request(mine, token, RequestProofSigner.Sign(world.Key, "GET", mine, Array.Empty<byte>(), DateTimeOffset.UtcNow)));
                    HttpStatusCode otherHost = Send(raw, Request(mine, token, RequestProofSigner.Sign(world.Key, "GET", mine, Array.Empty<byte>(), DateTimeOffset.UtcNow, CanonicalRequest.DefaultAlgorithm, 2, "https://other.test")));
                    RequestProofHeaders good = RequestProofSigner.Sign(world.Key, "GET", mine, Array.Empty<byte>(), DateTimeOffset.UtcNow, CanonicalRequest.DefaultAlgorithm, 2, StandInDeskServer.Origin);
                    HttpStatusCode first = Send(raw, Request(mine, token, good));
                    HttpStatusCode repeated = Send(raw, Request(mine, token, good));
                    HttpStatusCode enroll = Send(raw, new HttpRequestMessage(HttpMethod.Post, new Uri(StandInDeskServer.Host, "/actor/enroll")));
                    return new RefusalOutcome(missing, version1, otherHost, first, repeated, enroll);
                })
                .TheTest
                .ShouldPass<RefusalOutcome>((because, outcome) =>
                {
                    because.ItsTrue("no signature: 401", outcome.Missing == HttpStatusCode.Unauthorized);
                    because.ItsTrue("a version 1 proof: 401", outcome.Version1 == HttpStatusCode.Unauthorized);
                    because.ItsTrue("a proof for another host: 401", outcome.OtherHost == HttpStatusCode.Unauthorized);
                    because.ItsTrue("a good proof: 200", outcome.First == HttpStatusCode.OK);
                    because.ItsTrue("the same proof again: 401", outcome.Repeated == HttpStatusCode.Unauthorized);
                    because.ItsTrue("enrollment: 404", outcome.Enroll == HttpStatusCode.NotFound);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void FailEveryWriteTheDeskDidntSave()
        {
            When.A<DeskScenario>("saves at version 0 then 1, and reports stale, closed, forbidden, unknown, too large, rate limited and a refused key as failures naming what to do", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    using DeskWorld web = client.Another("web");
                    byte[] body0 = Status(0);
                    long first = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", body0));
                    WriteFailure stale = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Status(0)));
                    long second = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Status(1)));
                    WriteFailure forbidden = web.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", DeskJson.Bytes(new StatusBody(2, "web", "done", 0, "Mine now", null, null, null, Array.Empty<DeskLinkData>(), null, Array.Empty<string>()))));
                    WriteFailure unknown = client.Fail(commands => commands.RemoveAsync("status", "nope", 1));
                    client.Server.PutQuestion("q1", "client", 3, true);
                    WriteFailure closed = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "questions/q1/withdraw", DeskJson.Bytes(new VersionBody(3))));
                    client.Server.NextStatus = HttpStatusCode.RequestEntityTooLarge;
                    WriteFailure tooLarge = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s2", Status(0)));
                    client.Server.NextStatus = HttpStatusCode.TooManyRequests;
                    WriteFailure limited = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s2", Status(0)));
                    long removed = client.Run(commands => commands.RemoveAsync("status", "s1", 2));
                    client.Server.Remove(client.Handle);
                    WriteFailure refusedKey = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s3", Status(0)));
                    string removeTarget = client.Server.Requests.Last(request => request.Method == "DELETE").Target;
                    return new WriteOutcomes(first, stale, second, forbidden, unknown, closed, tooLarge, limited, removed, refusedKey, client.Server.Records.ContainsKey("status/s1"), removeTarget, client.Server.DeleteBodies);
                })
                .TheTest
                .ShouldPass<WriteOutcomes>((because, outcome) =>
                {
                    because.ItsTrue($"version 0 creates at version 1 ({outcome.First})", outcome.First == 1);
                    because.ItsTrue($"version 0 again is stale, naming version 1 ({outcome.Stale.Message})", outcome.Stale.Outcome == DeskOutcome.Stale && outcome.Stale.Version == 1 && outcome.Stale.Message.Contains("version 1", StringComparison.Ordinal));
                    because.ItsTrue($"the version read saves at 2 ({outcome.Second})", outcome.Second == 2);
                    because.ItsTrue("another lane's write is forbidden", outcome.Forbidden.Outcome == DeskOutcome.Forbidden);
                    because.ItsTrue("removing a missing record is unknown", outcome.Unknown.Outcome == DeskOutcome.Unknown);
                    because.ItsTrue($"withdrawing an answered question is closed ({outcome.Closed.Message})", outcome.Closed.Outcome == DeskOutcome.Closed && outcome.Closed.Message.Contains("new id", StringComparison.Ordinal));
                    because.ItsTrue("413 is too large", outcome.TooLarge.Outcome == DeskOutcome.TooLarge);
                    because.ItsTrue($"429 is rate limited, with its Retry-After ({outcome.Limited.Message})", outcome.Limited.Outcome == DeskOutcome.RateLimited && outcome.Limited.Message.Contains("7 seconds", StringComparison.Ordinal));
                    because.ItsTrue("remove at the version read works, and the record is gone", outcome.Removed > 0 && !outcome.StillThere);
                    because.ItsTrue($"a remove sends its version in the query and no body ({outcome.RemoveTarget}, {outcome.DeleteBodies} bodies)", outcome.RemoveTarget == "/desk/api/status/s1?version=2" && outcome.DeleteBodies == 0);
                    because.ItsTrue($"a key no longer in the lanes file is refused ({outcome.RefusedKey.Message})", outcome.RefusedKey.Outcome == DeskOutcome.InvalidProof);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void ListTheLanesOwnRecordsAndKeepCheckedForTheAssistant()
        {
            When.A<DeskScenario>("lists mine as {epoch, revision, lane, status, reminders, guides, questions, board} with each record's version, and POST checked is refused for a lane but saved for the assistant", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    using DeskWorld assistant = client.Another("assistant");
                    client.Run(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Status(0)));
                    client.Run(commands => commands.WriteAsync(HttpMethod.Post, "lane", DeskJson.Bytes(new LaneBody(0, "client", "the bam CLI", "building bam desk", Array.Empty<string>(), null))));
                    client.Server.PutQuestion("q1", "client", 1, false);
                    client.Run(commands => commands.MineAsync(null));
                    DeskReply laneChecked = client.Run(commands => commands.Api.SendAsync(HttpMethod.Post, "checked", null));
                    DeskReply assistantChecked = assistant.Run(commands => commands.Api.SendAsync(HttpMethod.Post, "checked", null));
                    return new MineOutcome(client.Output.ToString(), laneChecked.Outcome, assistantChecked.Outcome, assistantChecked.Body);
                })
                .TheTest
                .ShouldPass<MineOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"mine lists the status item with its version and title ({outcome.Printed})", outcome.Printed.Contains("s1  version 1  Building", StringComparison.Ordinal));
                    because.ItsTrue("mine lists every kind, empty ones included", outcome.Printed.Contains("reminders: 0", StringComparison.Ordinal) && outcome.Printed.Contains("guides: 0", StringComparison.Ordinal));
                    because.ItsTrue($"mine lists a question by its text, since questions have no title ({outcome.Printed})", outcome.Printed.Contains("questions: 1", StringComparison.Ordinal) && outcome.Printed.Contains("q1  version 1  Ship q1?", StringComparison.Ordinal));
                    because.ItsTrue("the board is shown by what the lane is doing", outcome.Printed.Contains("board: version 1  building bam desk", StringComparison.Ordinal));
                    because.ItsTrue("a lane's POST checked is forbidden", outcome.LaneChecked == DeskOutcome.Forbidden);
                    because.ItsTrue($"the assistant's is saved, with checkedAt ({outcome.AssistantBody})", outcome.AssistantChecked == DeskOutcome.Saved && outcome.AssistantBody.Contains("checkedAt", StringComparison.Ordinal));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void PrintWhatAnAnswerCantStartAndMarkOnlyTheLanesOwnPickedUp()
        {
            When.A<DeskScenario>("prints each answer with the full list of what it can't start, and marks picked up only answers to the reading lane's own questions", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    using DeskWorld assistant = client.Another("assistant");
                    client.Server.Answer("q-client", "client", 2, 1);
                    client.Server.Answer("q-web", "web", 4, 2, "client");
                    client.Server.Answer("q-assistant", "assistant", 1, 3);
                    AnswersReply read = client.Run(commands => commands.AnswersAsync());
                    List<string> clientMarked = client.Server.PickedUp.ToList();
                    client.Server.PickedUp.Clear();
                    assistant.Run(commands => commands.AnswersAsync());
                    List<string> assistantMarked = client.Server.PickedUp.ToList();
                    string printed = client.Output.ToString();
                    int blocks = printed.Split("It can't start these").Length - 1;
                    bool everyItem = DeskText.CannotStart.All(item => printed.Split(item).Length - 1 == blocks);
                    return new AnswersOutcome(read.Answers!.Count, blocks, everyItem, printed.Contains("isn't a production go", StringComparison.Ordinal), clientMarked, assistantMarked);
                })
                .TheTest
                .ShouldPass<AnswersOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the client reads its own answer and the one it's named beside ({outcome.Read})", outcome.Read == 2);
                    because.ItsTrue($"each answer carries the can't-start list ({outcome.Blocks})", outcome.Blocks == 2);
                    because.ItsTrue("each list is complete", outcome.EveryItem);
                    because.ItsTrue("each answer says it isn't a production go", outcome.SaysNotAGo);
                    because.ItsTrue($"the client marks only its own question ({string.Join(",", outcome.ClientMarked)})", outcome.ClientMarked.SequenceEqual(new[] { "q-client" }));
                    because.ItsTrue($"the assistant marks only the assistant's question, not the lanes' ({string.Join(",", outcome.AssistantMarked)})", outcome.AssistantMarked.SequenceEqual(new[] { "q-assistant" }));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void PrintWhatANoteCantStartAndKeepTheInboxForTheAssistant()
        {
            When.A<DeskScenario>("prints each note and its thread with the can't-start list for the assistant, and a lane's key is refused", (scenario) =>
                {
                    using DeskWorld assistant = new DeskWorld("assistant");
                    using DeskWorld client = assistant.Another("client");
                    assistant.Server.Notes.Add(new StandInDeskServer.Note("n1", "Please look at\nthe \u001b[31mbuild\u001b[0m", 1));
                    assistant.Server.Notes.Add(new StandInDeskServer.Note("n2", "And deploy dev", 2));
                    InboxReply read = assistant.Run(commands => commands.InboxAsync());
                    WriteFailure refused = client.Fail(commands => commands.InboxAsync());
                    string printed = assistant.Output.ToString();
                    return new InboxOutcome(read.Notes!.Count, printed.Split("It can't start these").Length - 1, printed.Contains('\u001b'), printed.Contains("On it.", StringComparison.Ordinal), printed.Contains("Image ab12", StringComparison.Ordinal), refused.Outcome);
                })
                .TheTest
                .ShouldPass<InboxOutcome>((because, outcome) =>
                {
                    because.ItsTrue("both notes are read", outcome.Read == 2);
                    because.ItsTrue("each note carries the can't-start list", outcome.Blocks == 2);
                    because.ItsTrue("escape sequences in a note aren't printed", !outcome.HasEscape);
                    because.ItsTrue("the thread and images are shown", outcome.ShowsThread && outcome.ShowsImage);
                    because.ItsTrue("a lane's key can't read the Inbox", outcome.LaneRefused == DeskOutcome.Forbidden);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void ReadEverythingAgainWhenTheEpochChanges()
        {
            When.A<DeskScenario>("keeps epoch and revision together, takes the full set when the desk's epoch changes, and sends the new epoch next time", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    client.Server.Answer("q1", "client", 1, 5);
                    client.Run(commands => commands.AnswersAsync());
                    DeskCursorData? before = client.Place.Cursor(client.Handle, DeskLaneCommands.AnswersRead);
                    client.Server.Answers.Clear();
                    client.Server.Epoch = "e2";
                    client.Server.Answer("q2", "client", 1, 1);
                    client.Server.Answer("q3", "client", 1, 2);
                    AnswersReply after = client.Run(commands => commands.AnswersAsync());
                    DeskCursorData? kept = client.Place.Cursor(client.Handle, DeskLaneCommands.AnswersRead);
                    client.Run(commands => commands.AnswersAsync());
                    string lastQuery = client.Server.Requests.Last(request => request.Target.StartsWith("/desk/api/answers", StringComparison.Ordinal)).Target;
                    return new EpochOutcome(before, after.Answers!.Count, kept, lastQuery, client.Info.ToString().Contains("new epoch", StringComparison.Ordinal));
                })
                .TheTest
                .ShouldPass<EpochOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the first read kept e1.5 ({outcome.Before})", outcome.Before == new DeskCursorData("e1", 5));
                    because.ItsTrue($"after the restore it took everything from revision 0 ({outcome.AfterCount})", outcome.AfterCount == 2);
                    because.ItsTrue($"it kept the new epoch with its revision ({outcome.Kept})", outcome.Kept == new DeskCursorData("e2", 2));
                    because.ItsTrue($"the next read sends the new epoch ({outcome.LastQuery})", outcome.LastQuery == "/desk/api/answers?epoch=e2&since=2");
                    because.ItsTrue("it said the desk started a new epoch", outcome.SaidNewEpoch);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void ResumeTheEventStreamByLastEventId()
        {
            When.A<DeskScenario>("opens from the place its first read gave, reconnects after each drop with Last-Event-ID, keeps each event once, takes a new epoch's events whatever their revision, and reads the inbox on InboxChanged", (scenario) =>
                {
                    using DeskWorld assistant = new DeskWorld("assistant");
                    StandInDeskServer server = assistant.Server;
                    server.EventsPerConnection = 2;
                    server.OnEventsRequested = desk =>
                    {
                        // The changes land after the watch's first read, so the stream carries them.
                        desk.OnEventsRequested = null;
                        for (int revision = 1; revision <= 4; revision++)
                        {
                            desk.Events.Add(new StandInDeskServer.StreamedEvent("e1", revision, revision == 3 ? "InboxChanged" : "StatusChanged", "r" + revision));
                        }

                        desk.Notes.Add(new StandInDeskServer.Note("n1", "Hello from the owner", 3));
                    };
                    IReadOnlyList<DeskEventData> first = assistant.Run(commands => new DeskWatch(commands) { MaxConnections = 3, Delay = (wait, token) => Task.CompletedTask }.RunAsync(CancellationToken.None));
                    List<string?> resumed = server.LastEventIds.ToList();
                    server.Epoch = "e2";
                    server.Events.Add(new StandInDeskServer.StreamedEvent("e2", 1, "Resync", null));
                    IReadOnlyList<DeskEventData> second = assistant.Run(commands => new DeskWatch(commands) { MaxConnections = 1 }.RunAsync(CancellationToken.None));
                    DeskCursorData? kept = assistant.Place.Cursor(assistant.Handle, DeskWatch.EventsRead);
                    return new WatchOutcome(first.Select(item => item.Epoch + "." + item.Revision).ToList(), resumed, second.Select(item => item.Epoch + "." + item.Revision).ToList(), kept,
                        assistant.Output.ToString().Contains("Hello from the owner", StringComparison.Ordinal), server.Checked);
                })
                .TheTest
                .ShouldPass<WatchOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"it kept e1.1 to e1.4 once each ({string.Join(",", outcome.First)})", outcome.First.SequenceEqual(new[] { "e1.1", "e1.2", "e1.3", "e1.4" }));
                    because.ItsTrue($"each reconnect resumed from the last kept event ({string.Join(",", outcome.Resumed.Select(id => id ?? "none"))})", outcome.Resumed.SequenceEqual(new string?[] { "e1.0", "e1.2", "e1.4" }));
                    because.ItsTrue($"after the restore it took e2.1 though its revision is lower ({string.Join(",", outcome.Second)})", outcome.Second.SequenceEqual(new[] { "e2.1" }));
                    because.ItsTrue($"its place is the new epoch's ({outcome.Kept})", outcome.Kept == new DeskCursorData("e2", 1));
                    because.ItsTrue("the owner's note was printed when the inbox changed", outcome.PrintedNote);
                    because.ItsTrue($"the assistant's watch told the desk it checked on each connection ({outcome.Checked})", outcome.Checked == 4);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void TakeTheNewVersionFromEveryWriteRemovesAndQuestionActionsIncluded()
        {
            When.A<DeskScenario>("every save returns the old version plus one: a remove takes the next version and a record made again continues from it, and withdraw, picked-up and result return the question's new version", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    long created = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Status(0)));
                    long updated = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Status(1)));
                    long removed = client.Run(commands => commands.RemoveAsync("status", "s1", 2));
                    WriteFailure fromZero = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Status(0)));
                    long again = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Status(removed)));
                    client.Server.PutQuestion("q-open", "client", 1, false);
                    long withdrawn = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "questions/q-open/withdraw", DeskJson.Bytes(new VersionBody(1))));
                    client.Server.PutQuestion("q-done", "client", 5, true);
                    long pickedUp = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "questions/q-done/picked-up", DeskJson.Bytes(new VersionBody(5))));
                    long result = client.Run(commands => commands.WriteAsync(HttpMethod.Post, "questions/q-done/result", DeskJson.Bytes(new TextBody(6, "Shipped to dev"))));
                    return new VersionOutcome(created, updated, removed, fromZero, again, withdrawn, pickedUp, result);
                })
                .TheTest
                .ShouldPass<VersionOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"create and update return 1 then 2 ({outcome.Created}, {outcome.Updated})", outcome.Created == 1 && outcome.Updated == 2);
                    because.ItsTrue($"the remove returns 3 ({outcome.Removed})", outcome.Removed == 3);
                    because.ItsTrue($"making it again from 0 is stale, naming 3 ({outcome.FromZero.Message})", outcome.FromZero.Outcome == DeskOutcome.Stale && outcome.FromZero.Version == 3);
                    because.ItsTrue($"making it again at the removed version continues to 4 ({outcome.Again})", outcome.Again == 4);
                    because.ItsTrue($"withdraw returns the question's new version ({outcome.Withdrawn})", outcome.Withdrawn == 2);
                    because.ItsTrue($"picked-up and result return 6 then 7 ({outcome.PickedUp}, {outcome.Result})", outcome.PickedUp == 6 && outcome.Result == 7);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void SayNotAnsweredYetAndReportAMalformedBody()
        {
            When.A<DeskScenario>("picked-up or result on an unanswered question fails as not answered yet (409 not_answered), an id that doesn't exist is unknown (404), and a body the desk can't read is invalid (400)", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    client.Server.PutQuestion("q-open", "client", 2, false);
                    WriteFailure pickedUp = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "questions/q-open/picked-up", DeskJson.Bytes(new VersionBody(2))));
                    WriteFailure result = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "questions/q-open/result", DeskJson.Bytes(new TextBody(2, "done"))));
                    WriteFailure missing = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "questions/q-none/picked-up", DeskJson.Bytes(new VersionBody(1))));
                    WriteFailure unreadable = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Encoding.UTF8.GetBytes("{\"version\": 0,")));
                    WriteFailure noVersion = client.Fail(commands => commands.WriteAsync(HttpMethod.Post, "status/s1", Encoding.UTF8.GetBytes("{\"title\":\"x\"}")));
                    return new NotAnsweredOutcome(pickedUp, result, missing, unreadable, noVersion, client.Server.Records["questions/q-open"].Version);
                })
                .TheTest
                .ShouldPass<NotAnsweredOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"picked-up on an unanswered question is not answered yet, naming its version ({outcome.PickedUp.Message})", outcome.PickedUp.Outcome == DeskOutcome.NotAnswered && outcome.PickedUp.Version == 2 && outcome.PickedUp.Message.Contains("not answered yet", StringComparison.Ordinal));
                    because.ItsTrue($"result on it is too ({outcome.Result.Message})", outcome.Result.Outcome == DeskOutcome.NotAnswered && outcome.Result.Message.Contains("not answered yet", StringComparison.Ordinal));
                    because.ItsTrue("the question kept its version", outcome.QuestionVersion == 2);
                    because.ItsTrue($"an id that doesn't exist is unknown ({outcome.Missing.Message})", outcome.Missing.Outcome == DeskOutcome.Unknown);
                    because.ItsTrue($"a body the desk can't read is invalid ({outcome.Unreadable.Message})", outcome.Unreadable.Outcome == DeskOutcome.Invalid && outcome.Unreadable.Message.Contains("malformed", StringComparison.Ordinal));
                    because.ItsTrue($"a body without a version is invalid ({outcome.NoVersion.Message})", outcome.NoVersion.Outcome == DeskOutcome.Invalid);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void NeverMissAChangeMadeBetweenTheReadAndTheStream()
        {
            When.A<DeskScenario>("with no place kept, the desk streams from now, so watch reads first and opens the stream from that read's place: an answer made between the read and the stream opening is still taken", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    StandInDeskServer server = client.Server;
                    server.Events.Add(new StandInDeskServer.StreamedEvent("e1", 1, "StatusChanged", "s0"));
                    string fromNow = client.Run(async commands =>
                    {
                        using HttpResponseMessage response = await commands.Api.OpenEventsAsync(null, null, CancellationToken.None);
                        return await response.Content.ReadAsStringAsync();
                    });
                    server.OnEventsRequested = desk =>
                    {
                        desk.OnEventsRequested = null;
                        desk.Answer("q-late", "client", 1, 2);
                        desk.Events.Add(new StandInDeskServer.StreamedEvent("e1", 2, "AnswerAdded", "q-late"));
                    };
                    IReadOnlyList<DeskEventData> kept = client.Run(commands => new DeskWatch(commands) { MaxConnections = 1 }.RunAsync(CancellationToken.None));
                    return new ReadFirstOutcome(fromNow.Contains("id:", StringComparison.Ordinal), server.LastEventIds.Last(), kept.Select(item => item.Epoch + "." + item.Revision).ToList(),
                        client.Output.ToString().Contains("Answer to q-late", StringComparison.Ordinal), server.PickedUp.ToList());
                })
                .TheTest
                .ShouldPass<ReadFirstOutcome>((because, outcome) =>
                {
                    because.ItsTrue("the stand-in streams from now when asked with no place", !outcome.NoPlaceSentEvents);
                    because.ItsTrue($"watch opened with the place its read gave ({outcome.OpenedWith ?? "none"})", outcome.OpenedWith == "e1.1");
                    because.ItsTrue($"it took the change made in between ({string.Join(",", outcome.Kept)})", outcome.Kept.SequenceEqual(new[] { "e1.2" }));
                    because.ItsTrue("it printed the late answer and marked it picked up", outcome.PrintedLateAnswer && outcome.PickedUp.SequenceEqual(new[] { "q-late" }));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void SurviveTheDeskChangingItsTokenKey()
        {
            When.A<DeskScenario>("after a site restart the desk's token key changes and every token is refused with 401: one client gets a new token through /actor/token once and sends again, for writes, reads and the event stream", (scenario) =>
                {
                    using DeskWorld client = new DeskWorld("client");
                    StandInDeskServer server = client.Server;
                    return client.Session(commands =>
                    {
                        commands.MineAsync(null).GetAwaiter().GetResult();
                        int tokensBefore = server.TokensIssued;
                        server.RotateTokenKey();
                        long saved = commands.WriteAsync(HttpMethod.Post, "status/s1", Status(0)).GetAwaiter().GetResult();
                        server.RotateTokenKey();
                        commands.MineAsync(null).GetAwaiter().GetResult();
                        server.OnEventsRequested = desk => desk.RotateTokenKey();
                        IReadOnlyList<DeskEventData> watched = new DeskWatch(commands) { MaxConnections = 2, Delay = (wait, token) => Task.CompletedTask }.RunAsync(CancellationToken.None).GetAwaiter().GetResult();
                        return new RotationOutcome(saved, server.TokensIssued - tokensBefore, server.Requests.Count(request => request.Refusal == "token"), server.LastEventIds.Count);
                    });
                })
                .TheTest
                .ShouldPass<RotationOutcome>((because, outcome) =>
                {
                    because.ItsTrue($"the write after the restart was saved ({outcome.Saved})", outcome.Saved == 1);
                    because.ItsTrue($"each refused token was replaced once ({outcome.NewTokens} new tokens, {outcome.Refused} refusals)", outcome.Refused >= 3 && outcome.NewTokens == outcome.Refused);
                    because.ItsTrue($"the watch connected again after its token was refused ({outcome.Connections} connections)", outcome.Connections == 2);
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        [UnitTest(RunSynchronously = true)]
        public void ParseItsCommandsThroughTheCli()
        {
            When.A<DeskScenario>("runs status set, answers and the card form of run through the CLI's broker, refuses a missing --version, a stray word, an option on run that skips the question, and lists every command in help", (scenario) =>
                {
                    string root = DeskWorld.TempRoot();
                    string? keysBefore = Environment.GetEnvironmentVariable(DeskKeys.RootVariable);
                    string? homeBefore = Environment.GetEnvironmentVariable(DeskPlace.RootVariable);
                    string? scriptsBefore = Environment.GetEnvironmentVariable(SavedScripts.RootVariable);
                    Func<HttpMessageHandler> networkBefore = DeskMenuContainer.NetworkFactory;
                    Environment.SetEnvironmentVariable(DeskKeys.RootVariable, Path.Combine(root, "keys"));
                    Environment.SetEnvironmentVariable(DeskPlace.RootVariable, Path.Combine(root, "home"));
                    Environment.SetEnvironmentVariable(SavedScripts.RootVariable, Path.Combine(root, "scripts"));
                    StandInDeskServer server = new StandInDeskServer();
                    try
                    {
                        DeskKeyEntry entry = new DeskKeys(Path.Combine(root, "keys"), "box", new StringWriter(), new StringWriter()) { RsaKeyLength = RsaKeyLength._2048 }.Create("client", "dev", null, false);
                        server.Admit(entry.Handle, "client", entry.PublicKey);
                        DeskMenuContainer.NetworkFactory = () => new KeepOpen(server);
                        ICommandBroker broker = CreateCliBroker();
                        string[] common = { "--level=dev", "--handle=" + entry.Handle, "--host=" + StandInDeskServer.Origin };
                        bool set = broker.BrokerCommand(new[] { "desk", "status", "set", "--id=s1", "--version=0", "--section=progress", "--title=Building" }.Concat(common).ToArray()).Success;
                        bool noVersion = broker.BrokerCommand(new[] { "desk", "status", "set", "--id=s2", "--section=progress", "--title=x" }.Concat(common).ToArray()).Success;
                        bool answers = broker.BrokerCommand(new[] { "desk", "answers" }.Concat(common).ToArray()).Success;
                        server.PutQuestion("q-open", "client", 1, false);
                        bool notAnswered = broker.BrokerCommand(new[] { "desk", "picked-up", "--id=q-open", "--version=1" }.Concat(common).ToArray()).Success;
                        bool notAnsweredSent = server.Requests.Any(request => request.Target == "/desk/api/questions/q-open/picked-up" && request.Handle is not null);
                        bool stray = broker.BrokerCommand(new[] { "desk", "answers", "extra" }.Concat(common).ToArray()).Success;
                        string[] card = DeskMenuContainer.NormalizeRun(new[] { "desk", "run", "deploy-dev" });
                        bool listed = broker.BrokerCommand(new[] { "desk", "run" }).Success;
                        bool dash = broker.BrokerCommand(DeskMenuContainer.NormalizeRun(new[] { "desk", "run", "-x" })).Success;
                        bool skip = broker.BrokerCommand(new[] { "desk", "run", "--id=deploy-dev", "--yes" }).Success;
                        bool two = broker.BrokerCommand(DeskMenuContainer.NormalizeRun(new[] { "desk", "run", "a", "b" })).Success;
                        HashSet<string> commands = new HashSet<string>(typeof(DeskMenuContainer).GetMethods()
                            .Select(method => method.GetCustomAttributes(typeof(ConsoleCommandAttribute), false).OfType<ConsoleCommandAttribute>().FirstOrDefault())
                            .Where(attribute => attribute is not null).Select(attribute => attribute!.OptionName ?? string.Empty), StringComparer.Ordinal);
                        return new CliOutcome(set, server.Records.ContainsKey("status/s1"), noVersion, answers, notAnswered, notAnsweredSent, stray, card, listed, dash, skip, two, commands);
                    }
                    finally
                    {
                        DeskMenuContainer.NetworkFactory = networkBefore;
                        Environment.SetEnvironmentVariable(DeskKeys.RootVariable, keysBefore);
                        Environment.SetEnvironmentVariable(DeskPlace.RootVariable, homeBefore);
                        Environment.SetEnvironmentVariable(SavedScripts.RootVariable, scriptsBefore);
                    }
                })
                .TheTest
                .ShouldPass<CliOutcome>((because, outcome) =>
                {
                    because.ItsTrue("bam desk status set runs and the desk has the item", outcome.Set && outcome.Stored);
                    because.ItsTrue("a write without --version is refused", !outcome.NoVersion);
                    because.ItsTrue("bam desk answers runs", outcome.Answers);
                    because.ItsTrue("picked-up on an unanswered question reached the desk and failed", outcome.NotAnsweredSent && !outcome.NotAnswered);
                    because.ItsTrue("a stray word is refused", !outcome.Stray);
                    because.ItsTrue($"bam desk run <id> reaches run with the id ({string.Join(" ", outcome.Card)})", outcome.Card.SequenceEqual(new[] { "desk", "run", "--id=deploy-dev" }));
                    because.ItsTrue("bam desk run alone lists the scripts", outcome.Listed);
                    because.ItsTrue("an id starting with - is refused", !outcome.Dash);
                    because.ItsTrue("there's no option that skips the question", !outcome.Skip);
                    because.ItsTrue("run takes one id, not two", !outcome.Two);
                    string[] expected = { "key-create", "key-show", "mine", "status-set", "status-remove", "reminder-set", "reminder-remove", "guide-set", "guide-remove", "lane-set", "ask", "withdraw", "result", "picked-up", "answers", "watch", "inbox", "inbox-reply", "inbox-seen", "inbox-done", "summary-set", "summary-remove", "script-save", "script-owner", "run" };
                    because.ItsTrue($"every command of the design's Lane API is there ({string.Join(",", expected.Where(name => !outcome.Commands.Contains(name)))} missing)", expected.All(outcome.Commands.Contains));
                    because.ItsTrue("there's no import command", !outcome.Commands.Any(name => name.Contains("import", StringComparison.Ordinal)));
                })
                .SoBeHappy()
                .UnlessItFailed();
        }

        private static byte[] Status(long version)
        {
            return DeskJson.Bytes(new StatusBody(version, "client", "progress", 0, "Building", "P2", null, null, Array.Empty<DeskLinkData>(), null, Array.Empty<string>()));
        }

        private static HttpRequestMessage Request(Uri target, string token, RequestProofHeaders? proof)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            proof?.ApplyTo(request);
            return request;
        }

        private static HttpStatusCode Send(HttpClient client, HttpRequestMessage request)
        {
            using HttpResponseMessage response = client.SendAsync(request).GetAwaiter().GetResult();
            return response.StatusCode;
        }

        private static ICommandBroker CreateCliBroker()
        {
            MenuSpecs.LoadList = MenuSpecs.Scan(typeof(DeskMenuContainer).Assembly).ToList();
            ServiceRegistry serviceRegistry = new ServiceRegistry();
            serviceRegistry.CombineWith(BamConsoleContext.Current.ServiceRegistry);
            serviceRegistry.CombineWith(BamCommandContext.Current.ServiceRegistry);
            serviceRegistry
                .For<ICommandArgumentParser>().Use<CommandArgumentParser>()
                .For<IBrokeredCommandArgumentProvider>().Use<SerializedFileBrokeredCommandArgumentProvider>()
                .For<ICommandBroker>().Use<CompositeCommandBroker>();
            return serviceRegistry.Get<ICommandBroker>();
        }

        public sealed class DeskScenario
        {
        }

        /// <summary>A handler the menu may dispose without disposing the shared stand-in.</summary>
        private sealed class KeepOpen : DelegatingHandler
        {
            private readonly StandInDeskServer _server;

            internal KeepOpen(StandInDeskServer server)
            {
                _server = server;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                using HttpMessageInvoker invoker = new HttpMessageInvoker(_server, false);
                return invoker.SendAsync(request, cancellationToken);
            }
        }

        /// <summary>A lane's key, the stand-in desk and the commands, writing to strings.</summary>
        private sealed class DeskWorld : IDisposable
        {
            private readonly EccKeyPair _pair = new EccKeyPair();

            internal DeskWorld(string lane, StandInDeskServer? server = null, string? root = null)
            {
                Lane = lane;
                Handle = lane + ".box.dev";
                Server = server ?? new StandInDeskServer();
                Root = root ?? TempRoot();
                Server.Admit(Handle, lane, _pair.PublicPem);
                Place = new DeskPlace(Root, "dev");
            }

            internal string Lane { get; }

            internal string Handle { get; }

            internal StandInDeskServer Server { get; }

            internal string Root { get; }

            internal DeskPlace Place { get; }

            internal IPrivateKeyProvider Key => new PrivateKeyProvider(_pair.PrivateKey.Value);

            internal StringWriter Output { get; } = new StringWriter();

            internal StringWriter Info { get; } = new StringWriter();

            internal DeskWorld Another(string lane) => new DeskWorld(lane, Server, Root);

            internal T Run<T>(Func<DeskLaneCommands, Task<T>> action)
            {
                using DeskSigner signer = new DeskSigner(Lane, Handle, "dev", Key);
                using DeskApi api = new DeskApi(signer, StandInDeskServer.Host, Server, TimeProvider.System);
                return action(new DeskLaneCommands(api, Place, Output, Info)).GetAwaiter().GetResult();
            }

            /// <summary>Runs several commands through one signed client, as a long-lived session does.</summary>
            internal T Session<T>(Func<DeskLaneCommands, T> action)
            {
                using DeskSigner signer = new DeskSigner(Lane, Handle, "dev", Key);
                using DeskApi api = new DeskApi(signer, StandInDeskServer.Host, Server, TimeProvider.System);
                return action(new DeskLaneCommands(api, Place, Output, Info));
            }

            internal WriteFailure Fail<T>(Func<DeskLaneCommands, Task<T>> action)
            {
                try
                {
                    Run(action);
                    return new WriteFailure(DeskOutcome.Saved, null, "saved");
                }
                catch (DeskRefusedException refused)
                {
                    return new WriteFailure(refused.Outcome, refused.Version, refused.Message);
                }
            }

            internal string ServerToken()
            {
                using HttpClient client = new HttpClient(Server, false);
                Bam.Protocol.Server.BamJwtToken clientToken = new Bam.Protocol.Server.BamJwtToken("s", Handle, "client", TimeSpan.FromMinutes(2)) { Audience = StandInDeskServer.Origin };
                string json = "{\"clientToken\":\"" + clientToken.Encode(_pair.PrivateKey.Value) + "\"}";
                using HttpResponseMessage response = client.PostAsync(new Uri(StandInDeskServer.Host, "/actor/token"), new StringContent(json, Encoding.UTF8, "application/json")).GetAwaiter().GetResult();
                return System.Text.Json.Nodes.JsonNode.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult())!["token"]!.GetValue<string>();
            }

            internal static string TempRoot()
            {
                string root = Path.Combine(Path.GetTempPath(), "bam-desk-tests", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                return root;
            }

            public void Dispose()
            {
            }
        }

        private sealed record WriteFailure(DeskOutcome Outcome, long? Version, string Message);

        private sealed record SignedOutcome(int Requests, int Accepted, bool AllVersion2, List<string> Targets);

        private sealed record RefusalOutcome(HttpStatusCode Missing, HttpStatusCode Version1, HttpStatusCode OtherHost, HttpStatusCode First, HttpStatusCode Repeated, HttpStatusCode Enroll);

        private sealed record WriteOutcomes(long First, WriteFailure Stale, long Second, WriteFailure Forbidden, WriteFailure Unknown, WriteFailure Closed, WriteFailure TooLarge, WriteFailure Limited, long Removed, WriteFailure RefusedKey, bool StillThere, string RemoveTarget, int DeleteBodies);

        private sealed record MineOutcome(string Printed, DeskOutcome LaneChecked, DeskOutcome AssistantChecked, string AssistantBody);

        private sealed record AnswersOutcome(int Read, int Blocks, bool EveryItem, bool SaysNotAGo, List<string> ClientMarked, List<string> AssistantMarked);

        private sealed record InboxOutcome(int Read, int Blocks, bool HasEscape, bool ShowsThread, bool ShowsImage, DeskOutcome LaneRefused);

        private sealed record EpochOutcome(DeskCursorData? Before, int AfterCount, DeskCursorData? Kept, string LastQuery, bool SaidNewEpoch);

        private sealed record WatchOutcome(List<string> First, List<string?> Resumed, List<string> Second, DeskCursorData? Kept, bool PrintedNote, int Checked);

        private sealed record VersionOutcome(long Created, long Updated, long Removed, WriteFailure FromZero, long Again, long Withdrawn, long PickedUp, long Result);

        private sealed record NotAnsweredOutcome(WriteFailure PickedUp, WriteFailure Result, WriteFailure Missing, WriteFailure Unreadable, WriteFailure NoVersion, long QuestionVersion);

        private sealed record ReadFirstOutcome(bool NoPlaceSentEvents, string? OpenedWith, List<string> Kept, bool PrintedLateAnswer, List<string> PickedUp);

        private sealed record RotationOutcome(long Saved, int NewTokens, int Refused, int Connections);

        private sealed record CliOutcome(bool Set, bool Stored, bool NoVersion, bool Answers, bool NotAnswered, bool NotAnsweredSent, bool Stray, string[] Card, bool Listed, bool Dash, bool Skip, bool Two, HashSet<string> Commands);
    }
}
