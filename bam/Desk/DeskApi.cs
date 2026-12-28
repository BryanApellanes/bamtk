using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Bam.Protocol.Client;

namespace Bam.Desk
{
    /// <summary>
    /// Sends requests to the desk's lane API (<c>/desk/api</c>, bam.sites#236), every one of them, reads included, signed
    /// with the lane's own key as a <c>BAM-REQUEST-PROOF-2</c> proof for the desk's origin, through bam.protocol's
    /// <see cref="ActorAuthRequestDecorator"/>. It never follows a redirect, so a signed request and its token never
    /// reach another address.
    /// </summary>
    public sealed class DeskApi : IDisposable
    {
        /// <summary>The path every lane route is under.</summary>
        public const string BasePath = "/desk/api/";

        private readonly HttpClient _client;
        private readonly ActorAuthRequestDecorator _decorator;

        /// <summary>Makes the client.</summary>
        /// <param name="signer">The lane's key.</param>
        /// <param name="host">The desk's https origin.</param>
        /// <param name="network">What sends the requests: a handler that doesn't follow redirects, or a test's stand-in.</param>
        /// <param name="clock">The clock proofs are dated by.</param>
        /// <param name="tokenPath">The desk's token route, which the decorator asks for a server token.</param>
        public DeskApi(DeskSigner signer, Uri host, HttpMessageHandler network, TimeProvider clock, string tokenPath = DefaultTokenPath)
        {
            ArgumentNullException.ThrowIfNull(signer);
            ArgumentNullException.ThrowIfNull(host);
            ArgumentNullException.ThrowIfNull(network);
            ArgumentNullException.ThrowIfNull(clock);
            Signer = signer;
            Host = host;
            _client = new HttpClient(network, false) { Timeout = Timeout.InfiniteTimeSpan };
            string origin = host.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
            _decorator = new ActorAuthRequestDecorator(signer.PrivateKey, signer.Handle, host, new ActorAuthRequestDecoratorOptions
            {
                ProofVersion = 2,
                ProofAudience = origin,
                Audience = origin,
                TokenPath = tokenPath,
                Clock = clock,
                TokenClient = new HttpClient(network, false),
            });
        }

        /// <summary>The token route bam.protocol's actor authentication answers on.</summary>
        public const string DefaultTokenPath = "/actor/token";

        /// <summary>The lane's key.</summary>
        public DeskSigner Signer { get; }

        /// <summary>The desk's origin.</summary>
        public Uri Host { get; }

        /// <summary>A handler for real use: no redirects followed, no cookies kept.</summary>
        /// <returns>The handler.</returns>
        public static HttpMessageHandler Network()
        {
            return new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        }

        /// <summary>Sends a signed request and reads the whole reply.</summary>
        /// <param name="method">The method.</param>
        /// <param name="route">The route under <see cref="BasePath"/>, with its query, such as <c>status/x</c>.</param>
        /// <param name="body">The JSON body, or null for none.</param>
        /// <param name="cancellationToken">Cancels the request.</param>
        /// <returns>What the desk said.</returns>
        public async Task<DeskReply> SendAsync(HttpMethod method, string route, byte[]? body, CancellationToken cancellationToken = default)
        {
            using HttpResponseMessage response = await SendSignedAsync(method, route, body, null, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return DeskReply.From(response, text);
        }

        /// <summary>Opens the event stream: a signed <c>GET events</c> that resumes after <paramref name="lastEventId"/>.</summary>
        /// <param name="cursor">The cursor the query carries, if any.</param>
        /// <param name="lastEventId">The last event's id, <c>&lt;epoch&gt;.&lt;revision&gt;</c>, if any.</param>
        /// <param name="cancellationToken">Cancels the stream.</param>
        /// <returns>The response, its body not yet read; the caller disposes it.</returns>
        public Task<HttpResponseMessage> OpenEventsAsync(DeskCursorData? cursor, string? lastEventId, CancellationToken cancellationToken)
        {
            return SendSignedAsync(HttpMethod.Get, "events" + Query(cursor), null, lastEventId, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }

        /// <summary>The query a "what's new since" read carries: <c>?epoch=&amp;since=</c>, empty without a cursor.</summary>
        /// <param name="cursor">The cursor.</param>
        /// <returns>The query.</returns>
        public static string Query(DeskCursorData? cursor)
        {
            return cursor is null
                ? string.Empty
                : "?epoch=" + Uri.EscapeDataString(cursor.Epoch) + "&since=" + cursor.Revision.ToString(CultureInfo.InvariantCulture);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _decorator.Dispose();
            _client.Dispose();
        }

        private async Task<HttpResponseMessage> SendSignedAsync(HttpMethod method, string route, byte[]? body, string? lastEventId, HttpCompletionOption completion, CancellationToken cancellationToken)
        {
            Uri target = new Uri(Host, BasePath + route);
            for (int attempt = 0; ; attempt++)
            {
                // A request can't be sent twice, so a resend is built, and signed with a fresh proof, again.
                HttpRequestMessage request = new HttpRequestMessage(method, target);
                byte[] bytes = body ?? Array.Empty<byte>();
                if (body is not null)
                {
                    request.Content = new ByteArrayContent(bytes);
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                }

                if (lastEventId is not null)
                {
                    request.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);
                }

                if (completion == HttpCompletionOption.ResponseHeadersRead)
                {
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                }

                try
                {
                    await _decorator.DecorateAsync(request, bytes, cancellationToken).ConfigureAwait(false);
                }
                catch (ActorAuthException refused)
                {
                    request.Dispose();
                    throw new DeskRefusedException(DeskOutcome.InvalidProof, $"The desk wouldn't give the key {Signer.Handle} a token ({refused.StatusCode}): check that the {Signer.Level} lanes file has the entry bam desk key show prints, and this machine's clock.");
                }

                HttpResponseMessage response = await _client.SendAsync(request, completion, cancellationToken).ConfigureAwait(false);

                if (attempt == 0 && await _decorator.ShouldResendAsync(request, response, cancellationToken).ConfigureAwait(false))
                {
                    response.Dispose();
                    request.Dispose();
                    continue;
                }

                request.Dispose();
                return response;
            }
        }
    }

    /// <summary>What a desk route answered, read into the outcomes the lane API defines.</summary>
    /// <param name="Outcome">The outcome.</param>
    /// <param name="Status">The HTTP status.</param>
    /// <param name="Version">The version the reply named: the new one when saved, the current one on a 409.</param>
    /// <param name="RetryAfter">How long to wait, on a 429.</param>
    /// <param name="Body">The reply's text.</param>
    public sealed record DeskReply(DeskOutcome Outcome, int Status, long? Version, TimeSpan? RetryAfter, string Body)
    {
        /// <summary>Reads a response.</summary>
        /// <param name="response">The response.</param>
        /// <param name="body">Its text.</param>
        /// <returns>The reply.</returns>
        public static DeskReply From(HttpResponseMessage response, string body)
        {
            ArgumentNullException.ThrowIfNull(response);
            int status = (int)response.StatusCode;
            DeskReplyBody? parsed = DeskJson.Read<DeskReplyBody>(body);
            TimeSpan? retryAfter = RetryAfterOf(response);
            DeskOutcome outcome = OutcomeOf(response.StatusCode, parsed?.Error);
            return new DeskReply(outcome, status, parsed?.Version, retryAfter, body);
        }

        /// <summary>The outcome a status and an <c>error</c> make. A 409 is never a save, whatever else it says.</summary>
        /// <param name="status">The status.</param>
        /// <param name="error">The <c>error</c> field.</param>
        /// <returns>The outcome.</returns>
        public static DeskOutcome OutcomeOf(HttpStatusCode status, string? error)
        {
            int code = (int)status;
            if (code >= 300 && code < 400)
            {
                return DeskOutcome.Redirected;
            }

            return status switch
            {
                HttpStatusCode.OK => DeskOutcome.Saved,
                HttpStatusCode.Conflict when string.Equals(error, "closed", StringComparison.Ordinal) => DeskOutcome.Closed,
                HttpStatusCode.Conflict when string.Equals(error, "not_answered", StringComparison.Ordinal) => DeskOutcome.NotAnswered,
                HttpStatusCode.Conflict => DeskOutcome.Stale,
                HttpStatusCode.BadRequest => DeskOutcome.Invalid,
                HttpStatusCode.Forbidden => DeskOutcome.Forbidden,
                HttpStatusCode.NotFound => DeskOutcome.Unknown,
                HttpStatusCode.Unauthorized => DeskOutcome.InvalidProof,
                HttpStatusCode.RequestEntityTooLarge => DeskOutcome.TooLarge,
                HttpStatusCode.TooManyRequests => DeskOutcome.RateLimited,
                _ => DeskOutcome.Failed,
            };
        }

        private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
        {
            RetryConditionHeaderValue? retry = response.Headers.RetryAfter;
            if (retry?.Delta is TimeSpan delta)
            {
                return delta;
            }

            if (retry?.Date is DateTimeOffset date)
            {
                TimeSpan wait = date - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
            }

            return null;
        }
    }

    /// <summary>The outcomes of a lane API request.</summary>
    public enum DeskOutcome
    {
        /// <summary>200: written, or read.</summary>
        Saved,

        /// <summary>409 <c>stale</c>: the record changed since it was read, or the id is taken at version 0.</summary>
        Stale,

        /// <summary>409 <c>closed</c>: the question is already answered, or the note's thread is full.</summary>
        Closed,

        /// <summary>409 <c>not_answered</c>: <c>picked-up</c> or <c>result</c> on a question the owner hasn't answered yet.</summary>
        NotAnswered,

        /// <summary>400 <c>invalid</c>: the desk couldn't read the body, or it was missing a field.</summary>
        Invalid,

        /// <summary>403: this lane may not do that.</summary>
        Forbidden,

        /// <summary>404: no such record or route.</summary>
        Unknown,

        /// <summary>401: the desk refused the signature or token.</summary>
        InvalidProof,

        /// <summary>413: the body is over the lane's limit.</summary>
        TooLarge,

        /// <summary>429: over the lane's rate limit.</summary>
        RateLimited,

        /// <summary>A redirect, which is never followed.</summary>
        Redirected,

        /// <summary>Anything else.</summary>
        Failed,
    }
}
