namespace Tablix.Server.Services
{
    using System;
    using System.Diagnostics;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;

    /// <summary>
    /// Server-sent event response that never stays silent. Load balancers and proxies close a connection that carries
    /// no bytes for a while (60 seconds by default on an AWS Application Load Balancer), and a language model can be
    /// quiet for longer than that while it loads or reads a large prompt. Whenever nothing has been written for the
    /// configured interval, an SSE comment is sent; clients ignore comments.
    /// Thread safety: SendAsync may be called concurrently; frames are written one at a time.
    /// </summary>
    public sealed class KeepAliveStream : IAsyncDisposable
    {
        #region Private-Members

        private static readonly byte[] _Comment = Encoding.UTF8.GetBytes(": keep-alive\n\n");

        private readonly ApiRequest _Request;
        private readonly int _IntervalMs;
        private readonly SemaphoreSlim _WriteLock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Stop;
        private readonly Task _Loop;
        private long _LastWrite = Stopwatch.GetTimestamp();
        private bool _Finished = false;

        #endregion

        #region Constructors-and-Factories

        private KeepAliveStream(ApiRequest request, int intervalMs)
        {
            _Request = request;
            _IntervalMs = intervalMs;
            _Stop = CancellationTokenSource.CreateLinkedTokenSource(request.CancellationToken);
            _Loop = Task.Run(KeepAliveLoopAsync);
        }

        /// <summary>
        /// Prepare the response as an event stream and start sending keep-alive comments while it is idle.
        /// </summary>
        /// <param name="request">REST request whose response has not been started.</param>
        /// <param name="intervalMs">Longest time to stay silent, in milliseconds.</param>
        /// <returns>The stream. Dispose it when the response is complete.</returns>
        public static KeepAliveStream Start(ApiRequest request, int intervalMs)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (intervalMs < 1) throw new ArgumentOutOfRangeException(nameof(intervalMs));

            request.Http.Response.StatusCode = 200;
            request.Http.Response.ContentType = "text/event-stream";
            request.Http.Response.ChunkedTransfer = true;
            request.Http.Response.Headers.Add("Cache-Control", "no-cache");
            request.Http.Response.Headers.Add("X-Accel-Buffering", "no");
            return new KeepAliveStream(request, intervalMs);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send one event.
        /// </summary>
        /// <param name="eventName">Event name.</param>
        /// <param name="data">Event data on a single line, normally compact JSON.</param>
        /// <param name="final">Whether this event ends the response.</param>
        /// <returns>Task.</returns>
        public async Task SendAsync(string eventName, string data, bool final)
        {
            byte[] bytes = Encoding.UTF8.GetBytes("event: " + eventName + "\ndata: " + data + "\n\n");
            await WriteAsync(bytes, final, _Request.CancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Send a keep-alive comment immediately.
        /// </summary>
        /// <returns>Task.</returns>
        public Task SendKeepAliveAsync()
        {
            return WriteAsync(_Comment, false, _Request.CancellationToken);
        }

        /// <summary>
        /// Stop sending keep-alive comments.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            _Stop.Cancel();
            await _Loop.ConfigureAwait(false);
            _Stop.Dispose();
            _WriteLock.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task WriteAsync(byte[] bytes, bool final, CancellationToken token)
        {
            await _WriteLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Finished) return;
                if (final) _Finished = true;
                await _Request.Http.Response.SendChunk(bytes, final, token).ConfigureAwait(false);
                Volatile.Write(ref _LastWrite, Stopwatch.GetTimestamp());
            }
            finally
            {
                _WriteLock.Release();
            }
        }

        private async Task KeepAliveLoopAsync()
        {
            try
            {
                while (true)
                {
                    double idleMs = Stopwatch.GetElapsedTime(Volatile.Read(ref _LastWrite)).TotalMilliseconds;
                    if (idleMs >= _IntervalMs)
                    {
                        // A write that has begun is not canceled by disposal, so a comment is never cut in half.
                        _Stop.Token.ThrowIfCancellationRequested();
                        await SendKeepAliveAsync().ConfigureAwait(false);
                        idleMs = 0;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, _IntervalMs - idleMs)), _Stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Stopped, or the client went away; the handler sees the same failure on its next write.
            }
        }

        #endregion
    }
}
