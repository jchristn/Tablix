namespace Test.Shared
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Minimal OpenAI-compatible model provider for tests. Answers every request with a fixed non-streaming chat
    /// completion (or a configured error status), and records the W3C traceparent header of each request so tests can
    /// verify outbound trace propagation.
    /// </summary>
    public sealed class FakeModelProvider : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Base URL of the fake provider (for example http://127.0.0.1:50123/v1).
        /// </summary>
        public string BaseUrl
        {
            get { return "http://127.0.0.1:" + _Port + "/v1"; }
        }

        /// <summary>
        /// Root URL of the fake provider, for health checks.
        /// </summary>
        public string RootUrl
        {
            get { return "http://127.0.0.1:" + _Port + "/"; }
        }

        /// <summary>
        /// HTTP status code returned for every request. Default 200.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// Time to wait before answering a request, in milliseconds. Default 0.
        /// </summary>
        public int DelayMs { get; set; } = 0;

        /// <summary>
        /// Path of the last request, or null.
        /// </summary>
        public string LastPath { get; private set; } = null;

        /// <summary>
        /// Body of the last request, or null.
        /// </summary>
        public string LastBody { get; private set; } = null;

        /// <summary>
        /// Authorization header of the last request, or null.
        /// </summary>
        public string LastAuthorization { get; private set; } = null;

        /// <summary>
        /// Text sent piece by piece to requests that ask for a stream, or null to answer them with ordinary JSON.
        /// </summary>
        public string[] StreamParts { get; set; } = null;

        /// <summary>
        /// Delay after each streamed piece.
        /// </summary>
        public int StreamPartDelayMs { get; set; } = 0;

        /// <summary>
        /// Whether a stream ends without its end marker, as when a connection breaks.
        /// </summary>
        public bool StreamStopsEarly { get; set; } = false;

        /// <summary>
        /// Number of requests received.
        /// </summary>
        public int RequestCount
        {
            get { return Volatile.Read(ref _RequestCount); }
        }

        /// <summary>
        /// traceparent header values received, in order (null entries for requests without one).
        /// </summary>
        public List<string> TraceParents
        {
            get { return new List<string>(_TraceParents); }
        }

        #endregion

        #region Private-Members

        private readonly HttpListener _Listener = new HttpListener();
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly ConcurrentQueue<string> _TraceParents = new ConcurrentQueue<string>();
        private readonly int _Port;
        private readonly Task _Loop;
        private int _RequestCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start the fake provider on a free loopback port.
        /// </summary>
        public FakeModelProvider()
        {
            _Port = FreePort();
            _Listener.Prefixes.Add("http://127.0.0.1:" + _Port + "/");
            _Listener.Start();
            _Loop = Task.Run(LoopAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop the fake provider.
        /// </summary>
        public void Dispose()
        {
            _Stop.Cancel();
            try { _Listener.Stop(); } catch (Exception) { }
            try { _Listener.Close(); } catch (Exception) { }
            try { _Loop.Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task LoopAsync()
        {
            while (!_Stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _Listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(context));
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            try
            {
                Interlocked.Increment(ref _RequestCount);
                _TraceParents.Enqueue(context.Request.Headers["traceparent"]);

                LastPath = context.Request.Url.AbsolutePath;
                LastAuthorization = context.Request.Headers["Authorization"];
                LastBody = null;
                if (context.Request.HasEntityBody)
                {
                    using (System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.InputStream))
                    {
                        LastBody = await reader.ReadToEndAsync().ConfigureAwait(false);
                    }
                }

                if (DelayMs > 0) await Task.Delay(DelayMs).ConfigureAwait(false);

                if (StatusCode == 200 && StreamParts != null && LastBody != null && LastBody.Contains("\"stream\":true", StringComparison.Ordinal))
                {
                    await StreamAsync(context).ConfigureAwait(false);
                    return;
                }

                int status = StatusCode;
                string body = status == 200
                    ? "{\"id\":\"chatcmpl-test\",\"object\":\"chat.completion\",\"created\":1,\"model\":\"fake-model\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"There are 3 users.\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":11,\"completion_tokens\":5,\"total_tokens\":16}}"
                    : "{\"error\":{\"message\":\"simulated provider failure\",\"type\":\"server_error\"}}";

                byte[] bytes = Encoding.UTF8.GetBytes(body);
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                context.Response.Close();
            }
            catch (Exception)
            {
                try { context.Response.Abort(); } catch (Exception) { }
            }
        }

        private async Task StreamAsync(HttpListenerContext context)
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/event-stream";
            context.Response.SendChunked = true;
            foreach (string part in StreamParts)
            {
                string delta = System.Text.Json.JsonSerializer.Serialize(part);
                await WriteAsync(context, "data: {\"id\":\"s\",\"model\":\"fake-model\",\"choices\":[{\"index\":0,\"delta\":{\"content\":" + delta + "},\"finish_reason\":null}]}\n\n").ConfigureAwait(false);
                if (StreamPartDelayMs > 0) await Task.Delay(StreamPartDelayMs).ConfigureAwait(false);
            }

            if (!StreamStopsEarly)
                await WriteAsync(context, "data: {\"id\":\"s\",\"model\":\"fake-model\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n").ConfigureAwait(false);
            context.Response.Close();
        }

        private static async Task WriteAsync(HttpListenerContext context, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await context.Response.OutputStream.FlushAsync().ConfigureAwait(false);
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        #endregion
    }
}
