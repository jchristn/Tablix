namespace Tablix.Server.Services
{
    using System;
    using System.Text.Json;
    using System.Threading.Tasks;
    using Tablix.Core.Helpers;
    using WatsonWebserver.Core;

    /// <summary>
    /// Keeps slow JSON endpoints alive behind load balancers and proxies that close idle connections.
    /// A client opts in with an Accept header that includes text/event-stream. A request that finishes within the
    /// keep-alive interval is answered as ordinary JSON. A slower one becomes an event stream: comments while the work
    /// runs, then one "result" event with the HTTP status code and body the endpoint would have returned.
    /// </summary>
    public static class LongRunningRequest
    {
        /// <summary>
        /// Name of the event that carries the outcome.
        /// </summary>
        public const string ResultEvent = "result";

        /// <summary>
        /// Wrap a handler.
        /// </summary>
        /// <param name="handler">Handler to run.</param>
        /// <param name="intervalMs">Provides the keep-alive interval in milliseconds.</param>
        /// <param name="describeException">Maps a handler exception to a status code and error body.</param>
        /// <returns>Wrapped handler.</returns>
        public static Func<ApiRequest, Task<object>> Wrap(
            Func<ApiRequest, Task<object>> handler,
            Func<int> intervalMs,
            Func<Exception, (int StatusCode, object Body)> describeException)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (intervalMs == null) throw new ArgumentNullException(nameof(intervalMs));
            if (describeException == null) throw new ArgumentNullException(nameof(describeException));

            return async req =>
            {
                string accept = req.Http.Request.Headers?["Accept"];
                if (accept == null || !accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                    return await handler(req).ConfigureAwait(false);

                int interval = intervalMs();
                Task<object> work = handler(req);
                if (await Task.WhenAny(work, Task.Delay(interval)).ConfigureAwait(false) == work)
                    return await work.ConfigureAwait(false);

                await using KeepAliveStream stream = KeepAliveStream.Start(req, interval);
                object body;
                int statusCode;
                try
                {
                    await stream.SendKeepAliveAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The client is gone. Let the work finish or observe its own cancellation before giving up.
                }

                try
                {
                    body = await work.ConfigureAwait(false);
                    statusCode = req.Http.Response.StatusCode;
                }
                catch (Exception ex)
                {
                    (statusCode, body) = describeException(ex);
                }

                string json = "{\"StatusCode\":" + statusCode + ",\"Body\":" + (body == null ? "null" : Compact(Serializer.SerializeJson(body, false))) + "}";
                await stream.SendAsync(ResultEvent, json, true).ConfigureAwait(false);
                return null;
            };
        }

        private static string Compact(string json)
        {
            // Event data must stay on one line.
            if (json.IndexOf('\n') < 0 && json.IndexOf('\r') < 0) return json;
            using JsonDocument document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement);
        }
    }
}
