namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Tablix.Core.Helpers;
    using Tablix.Core.Settings;
    using Tablix.Server;
    using Touchstone.Core;

    /// <summary>
    /// Tests for requests that wait on a slow model provider: loading a model on request, and keeping the connection
    /// alive while the provider is silent so that load balancers do not close it.
    /// </summary>
    public static class TablixLongRequestSuites
    {
        #region Private-Members

        private const string _ApiKey = "sk-long-request-secret";
        private const int _IntervalMs = 100;
        private const int _SlowMs = 700;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Long request suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LongRequestSuite()
        {
            return new TestSuiteDescriptor(
                suiteId: "LongRequests",
                displayName: "Long requests",
                cases: new List<TestCaseDescriptor>
                {
                    TablixSuites.Case("LongRequests", "KeepAliveIntervalClamps", "Keep-alive interval defaults to 15 seconds and clamps", KeepAliveIntervalClampsAsync),
                    TablixSuites.Case("LongRequests", "ModelLoad", "Model load sends an empty chat to Ollama and nothing to other providers", token => WithServerAsync(ModelLoadAsync, token)),
                    TablixSuites.Case("LongRequests", "SlowJsonStaysAlive", "Slow JSON requests send keep-alives and then the original status and body", token => WithServerAsync(SlowJsonStaysAliveAsync, token)),
                    TablixSuites.Case("LongRequests", "SlowChatStreamStaysAlive", "Chat streams send keep-alives while the provider is silent", token => WithServerAsync(SlowChatStreamStaysAliveAsync, token)),
                    TablixSuites.Case("LongRequests", "ContextBuildOutlivesClient", "A database context build is saved after the client disconnects", token => WithServerAsync(ContextBuildOutlivesClientAsync, token)),
                    TablixSuites.Case("LongRequests", "ContextBuildStreamsProgress", "A streamed context build reports each stage and never saves a partial answer", token => WithServerAsync(ContextBuildStreamsProgressAsync, token)),
                    TablixSuites.Case("LongRequests", "StartupCrawlIsSaved", "The startup crawl updates the saved schema, and a failed one keeps it", StartupCrawlIsSavedAsync)
                });
        }

        #endregion

        #region Cases

        private static Task KeepAliveIntervalClampsAsync(CancellationToken token)
        {
            RestSettings rest = new RestSettings();
            Equal(15000, rest.KeepAliveIntervalMs, "Default interval mismatch.");
            rest.KeepAliveIntervalMs = 0;
            Equal(100, rest.KeepAliveIntervalMs, "Low clamp mismatch.");
            rest.KeepAliveIntervalMs = Int32.MaxValue;
            Equal(300000, rest.KeepAliveIntervalMs, "High clamp mismatch.");
            return Task.CompletedTask;
        }

        private static async Task ModelLoadAsync(HttpClient http, FakeModelProvider fake, CancellationToken token)
        {
            await AddProviderAsync(http, "ollama", "Ollama", fake.RootUrl, true, token).ConfigureAwait(false);
            await AddProviderAsync(http, "openai", "OpenAI", fake.BaseUrl, true, token).ConfigureAwait(false);
            await AddProviderAsync(http, "disabled", "Ollama", fake.RootUrl, false, token).ConfigureAwait(false);

            Reply loaded = await SendAsync(http, "/v1/model/ollama/load", null, false, token).ConfigureAwait(false);
            Equal(200, loaded.StatusCode, "Load status mismatch: " + loaded.Body);
            using (JsonDocument document = JsonDocument.Parse(loaded.Body))
            {
                True(document.RootElement.GetProperty("Success").GetBoolean(), "Load should succeed: " + loaded.Body);
                True(document.RootElement.GetProperty("Supported").GetBoolean(), "Ollama should support loading.");
                Equal("fake-model", document.RootElement.GetProperty("Model").GetString(), "Loaded model mismatch.");
            }

            Equal("/api/chat", fake.LastPath, "Load should use the chat endpoint without a doubled slash.");
            Equal("Bearer " + _ApiKey, fake.LastAuthorization, "Load should authenticate.");
            using (JsonDocument document = JsonDocument.Parse(fake.LastBody))
            {
                Equal("fake-model", document.RootElement.GetProperty("model").GetString(), "Requested model mismatch.");
                Equal(0, document.RootElement.GetProperty("messages").GetArrayLength(), "Load should not send a prompt.");
            }

            fake.StatusCode = 500;
            Reply failed = await SendAsync(http, "/v1/model/ollama/load", null, false, token).ConfigureAwait(false);
            Equal(200, failed.StatusCode, "A provider failure is a result, not a server error.");
            Contains(failed.Body, "simulated provider failure", "Load failure should carry the provider's error.");
            DoesNotContain(failed.Body, _ApiKey, "Load results must not contain the API key.");

            int requests = fake.RequestCount;
            Reply unsupported = await SendAsync(http, "/v1/model/openai/load", null, false, token).ConfigureAwait(false);
            using (JsonDocument document = JsonDocument.Parse(unsupported.Body))
                True(!document.RootElement.GetProperty("Supported").GetBoolean(), "OpenAI should not support loading.");
            Equal(409, (await SendAsync(http, "/v1/model/disabled/load", null, false, token).ConfigureAwait(false)).StatusCode, "Disabled provider status mismatch.");
            Equal(404, (await SendAsync(http, "/v1/model/missing/load", null, false, token).ConfigureAwait(false)).StatusCode, "Missing provider status mismatch.");
            Equal(requests, fake.RequestCount, "Nothing should be sent for unsupported, disabled, or missing providers.");
        }

        private static async Task SlowJsonStaysAliveAsync(HttpClient http, FakeModelProvider fake, CancellationToken token)
        {
            await AddProviderAsync(http, "ollama", "Ollama", fake.RootUrl, true, token).ConfigureAwait(false);
            await AddProviderAsync(http, "openai", "OpenAI", fake.BaseUrl, true, token).ConfigureAwait(false);

            Reply missing = await SendAsync(http, "/v1/model/missing/load", null, true, token).ConfigureAwait(false);
            Equal(404, missing.StatusCode, "A fast answer should keep its own status.");
            Equal("application/json", missing.ContentType, "A fast answer should stay plain JSON.");

            fake.DelayMs = _SlowMs;
            Reply plain = await SendAsync(http, "/v1/model/ollama/load", null, false, token).ConfigureAwait(false);
            Equal("application/json", plain.ContentType, "Clients that did not opt in should get plain JSON.");

            Reply slow = await SendAsync(http, "/v1/model/ollama/load", null, true, token).ConfigureAwait(false);
            Equal("text/event-stream", slow.ContentType, "A slow answer should be an event stream.");
            True(CountOf(slow.Body, ": keep-alive\n\n") >= 3, "Keep-alives should repeat while waiting: " + slow.Body);
            using (JsonDocument document = ResultOf(slow.Body))
            {
                Equal(200, document.RootElement.GetProperty("StatusCode").GetInt32(), "Result status mismatch.");
                True(document.RootElement.GetProperty("Body").GetProperty("Success").GetBoolean(), "Result body mismatch: " + slow.Body);
            }

            // A failure after the event stream began still reports the status the endpoint chose.
            fake.StatusCode = 500;
            Reply failed = await SendAsync(http, "/v1/chat", ChatBody("openai"), true, token).ConfigureAwait(false);
            Equal("text/event-stream", failed.ContentType, "A slow failure should be an event stream.");
            using (JsonDocument document = ResultOf(failed.Body))
                Equal(502, document.RootElement.GetProperty("StatusCode").GetInt32(), "Failure status mismatch: " + failed.Body);
        }

        private static async Task SlowChatStreamStaysAliveAsync(HttpClient http, FakeModelProvider fake, CancellationToken token)
        {
            await AddProviderAsync(http, "openai", "OpenAI", fake.BaseUrl, true, token).ConfigureAwait(false);
            fake.DelayMs = _SlowMs;
            fake.StatusCode = 500;

            Reply reply = await SendAsync(http, "/v1/chat/stream", ChatBody("openai"), false, token).ConfigureAwait(false);
            int started = reply.Body.IndexOf("event: started\n", StringComparison.Ordinal);
            int alive = reply.Body.IndexOf(": keep-alive\n\n", StringComparison.Ordinal);
            int ended = reply.Body.IndexOf("event: error\n", StringComparison.Ordinal);
            True(started >= 0 && alive > started && ended > alive, "Expected started, keep-alives, then error: " + reply.Body);
            True(CountOf(reply.Body, ": keep-alive\n\n") >= 3, "Keep-alives should repeat while the provider is silent: " + reply.Body);
            True(reply.Body.EndsWith("\n\n", StringComparison.Ordinal) && reply.Body.LastIndexOf(": keep-alive", StringComparison.Ordinal) < ended, "Nothing should follow the last event.");
        }

        private static async Task ContextBuildOutlivesClientAsync(HttpClient http, FakeModelProvider fake, CancellationToken token)
        {
            await AddProviderAsync(http, "openai", "OpenAI", fake.BaseUrl, true, token).ConfigureAwait(false);
            Equal(200, (await SendAsync(http, "/v1/database/long_db/crawl", null, false, token).ConfigureAwait(false)).StatusCode, "Crawl failed.");
            fake.DelayMs = 900;
            int before = fake.RequestCount;

            // One client opted in to keep-alives and one did not. Both leave while the model is working.
            foreach (bool acceptEvents in new[] { true, false })
            {
                Equal(200, (await SendAsync(http, "/v1/database/long_db/context", "{\"Context\":\"before\",\"Mode\":\"replace\"}", false, token).ConfigureAwait(false)).StatusCode, "Resetting context failed.");
                using (CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    leave.CancelAfter(350);
                    try
                    {
                        await SendAsync(http, "/v1/database/long_db/context/build", "{\"ProviderId\":\"openai\",\"Prompt\":\"Describe it.\"}", acceptEvents, leave.Token).ConfigureAwait(false);
                        throw new InvalidOperationException("The client should have left before the build finished.");
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }

                string context = "before";
                for (int attempt = 0; attempt < 60 && context == "before"; attempt++)
                {
                    await Task.Delay(100, token).ConfigureAwait(false);
                    using JsonDocument detail = JsonDocument.Parse(await http.GetStringAsync("/v1/database/long_db", token).ConfigureAwait(false));
                    context = detail.RootElement.GetProperty("Context").GetString();
                }

                True(context != "before", "The build should be saved after the client left (accept events: " + acceptEvents + ").");
            }

            Equal(before + 2, fake.RequestCount, "Each build should call the provider once.");
        }

        private static async Task ContextBuildStreamsProgressAsync(HttpClient http, FakeModelProvider fake, CancellationToken token)
        {
            const string path = "/v1/database/long_db/context/build/stream";
            const string body = "{\"ProviderId\":\"openai\",\"Prompt\":\"Describe it.\"}";
            await AddProviderAsync(http, "openai", "OpenAI", fake.BaseUrl, true, token).ConfigureAwait(false);
            Equal(200, (await SendAsync(http, "/v1/database/long_db/crawl", null, false, token).ConfigureAwait(false)).StatusCode, "Crawl failed.");

            Reply missing = await SendAsync(http, "/v1/database/none/context/build/stream", body, false, token).ConfigureAwait(false);
            Equal(404, missing.StatusCode, "A rejected request should keep its own status.");
            Equal("application/json", missing.ContentType, "A rejected request should stay plain JSON.");

            fake.StreamParts = new[] { "Orders ", "and ", "users." };
            fake.StreamPartDelayMs = 300;
            Reply built = await SendAsync(http, path, body, false, token).ConfigureAwait(false);
            Equal("text/event-stream", built.ContentType, "The build should be an event stream.");
            List<string> stages = new List<string>();
            string text = String.Empty;
            foreach (JsonElement evt in EventsOf(built.Body))
            {
                string stage = evt.GetProperty("Stage").GetString();
                if (stages.Count == 0 || stages[stages.Count - 1] != stage) stages.Add(stage);
                if (evt.TryGetProperty("Delta", out JsonElement delta)) text += delta.GetString();
                if (stage == "prepared")
                {
                    Equal(3, evt.GetProperty("TableCount").GetInt32(), "Table count mismatch.");
                    True(evt.GetProperty("PromptTokens").GetInt32() > 0, "The prompt size should be reported.");
                }

                if (stage == "completed")
                    Equal("Orders and users.", evt.GetProperty("Result").GetProperty("Context").GetString(), "Result mismatch.");
            }

            Equal("prepared,reading,writing,saving,completed", String.Join(",", stages), "Stage order mismatch.");
            Equal("Orders and users.", text, "The deltas should add up to the context.");
            Equal("Orders and users.", await ReadContextAsync(http, token).ConfigureAwait(false), "The context should be saved.");

            fake.StreamPartDelayMs = 0;
            fake.StreamParts = new[] { "Only half of" };
            fake.StreamStopsEarly = true;
            Reply broken = await SendAsync(http, path, body, false, token).ConfigureAwait(false);
            Contains(broken.Body, "event: failed\n", "A stream that stops early should fail.");
            Equal("Orders and users.", await ReadContextAsync(http, token).ConfigureAwait(false), "A partial answer must not replace saved context.");

            fake.StreamStopsEarly = false;
            fake.StatusCode = 500;
            Reply failed = await SendAsync(http, path, body, false, token).ConfigureAwait(false);
            Contains(failed.Body, "simulated provider failure", "The provider's error should be reported.");
            DoesNotContain(failed.Body, _ApiKey, "Errors must not contain the API key.");
        }

        private static async Task StartupCrawlIsSavedAsync(CancellationToken token)
        {
            string directory = CreateWorkspace(out string settingsFile, out string sampleDb, out int port);
            try
            {
                await RunAsync(async http =>
                {
                    await AddDatabaseAsync(http, sampleDb, token).ConfigureAwait(false);
                    Equal(200, (await SendAsync(http, "/v1/database/long_db/crawl", null, false, token).ConfigureAwait(false)).StatusCode, "Crawl failed.");
                }).ConfigureAwait(false);

                using (Microsoft.Data.Sqlite.SqliteConnection connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + sampleDb))
                {
                    await connection.OpenAsync(token).ConfigureAwait(false);
                    using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
                    command.CommandText = "ALTER TABLE users ADD COLUMN added_later TEXT";
                    await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                await RunAsync(async http =>
                {
                    string body = String.Empty;
                    for (int attempt = 0; attempt < 100 && !body.Contains("added_later", StringComparison.Ordinal); attempt++)
                    {
                        await Task.Delay(50, token).ConfigureAwait(false);
                        body = await http.GetStringAsync("/v1/database/long_db", token).ConfigureAwait(false);
                    }

                    Contains(body, "added_later", "The saved schema should follow the startup crawl.");
                }).ConfigureAwait(false);

                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                File.WriteAllText(sampleDb, new string('x', 4096));
                await RunAsync(async http =>
                {
                    await Task.Delay(1000, token).ConfigureAwait(false);
                    string body = await http.GetStringAsync("/v1/database/long_db", token).ConfigureAwait(false);
                    Contains(body, "added_later", "A failed startup crawl should keep the saved schema.");
                    Contains(body, "\"IsCrawled\":true", "A failed startup crawl should not mark the database as not crawled.");
                }).ConfigureAwait(false);
            }
            finally
            {
                DeleteWorkspace(directory);
            }

            async Task RunAsync(Func<HttpClient, Task> test)
            {
                using HttpClient http = CreateClient(port);
                TablixServer server = new TablixServer(settingsFile);
                try
                {
                    await server.StartAsync(token).ConfigureAwait(false);
                    await WaitForServerAsync(http, token).ConfigureAwait(false);
                    await test(http).ConfigureAwait(false);
                }
                finally
                {
                    await server.StopAsync().ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Helpers

        private static IEnumerable<JsonElement> EventsOf(string stream)
        {
            foreach (string line in stream.Split('\n'))
            {
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                    yield return JsonDocument.Parse(line.Substring(6)).RootElement;
            }
        }

        private static async Task<string> ReadContextAsync(HttpClient http, CancellationToken token)
        {
            using JsonDocument detail = JsonDocument.Parse(await http.GetStringAsync("/v1/database/long_db", token).ConfigureAwait(false));
            return detail.RootElement.GetProperty("Context").GetString();
        }

        private sealed record Reply(int StatusCode, string ContentType, string Body);

        private static async Task WithServerAsync(Func<HttpClient, FakeModelProvider, CancellationToken, Task> test, CancellationToken token)
        {
            string directory = CreateWorkspace(out string settingsFile, out string sampleDb, out int port);
            using FakeModelProvider fake = new FakeModelProvider();
            using HttpClient http = CreateClient(port);
            TablixServer server = new TablixServer(settingsFile);
            try
            {
                await server.StartAsync(token).ConfigureAwait(false);
                await WaitForServerAsync(http, token).ConfigureAwait(false);
                await AddDatabaseAsync(http, sampleDb, token).ConfigureAwait(false);
                await test(http, fake, token).ConfigureAwait(false);
            }
            finally
            {
                await server.StopAsync().ConfigureAwait(false);
                DeleteWorkspace(directory);
            }
        }

        private static string CreateWorkspace(out string settingsFile, out string sampleDb, out int port)
        {
            string directory = Path.Combine(Path.GetTempPath(), "tablix_long_requests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            settingsFile = Path.Combine(directory, "tablix.json");
            sampleDb = Path.Combine(directory, "sample.db");
            File.Copy(Path.Combine(TablixSuites.FindRepositoryRoot(), "docker", "database.db"), sampleDb, true);

            TablixSettings settings = new TablixSettings();
            settings.Rest.Hostname = "127.0.0.1";
            settings.Rest.Port = FreePort();
            settings.Rest.McpPort = FreePort();
            settings.Rest.KeepAliveIntervalMs = _IntervalMs;
            settings.Persistence.Filename = "tablix.db";
            settings.Logging.ConsoleLogging = false;
            settings.Logging.FileLogging = false;
            settings.Telemetry.OtlpEnable = false;
            settings.Telemetry.PrometheusEnable = false;
            File.WriteAllText(settingsFile, Serializer.SerializeJson(settings, true));
            port = settings.Rest.Port;
            return directory;
        }

        private static void DeleteWorkspace(string directory)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (Exception) { }
        }

        private static HttpClient CreateClient(int port)
        {
            HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(30), BaseAddress = new Uri("http://127.0.0.1:" + port) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer tablixadmin");
            return http;
        }

        private static async Task AddDatabaseAsync(HttpClient http, string filename, CancellationToken token)
        {
            Reply database = await SendAsync(http, "/v1/database", "{\"Id\":\"long_db\",\"Name\":\"Long\",\"Type\":\"Sqlite\",\"Filename\":" + JsonSerializer.Serialize(filename) + ",\"AllowedQueries\":[\"SELECT\"]}", false, token).ConfigureAwait(false);
            Equal(201, database.StatusCode, "Adding the database failed: " + database.Body);
        }

        private static async Task WaitForServerAsync(HttpClient http, CancellationToken token)
        {
            for (int attempt = 0; attempt < 50; attempt++)
            {
                try
                {
                    using HttpResponseMessage response = await http.GetAsync("/", token).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) return;
                }
                catch (HttpRequestException)
                {
                }

                await Task.Delay(100, token).ConfigureAwait(false);
            }

            throw new TimeoutException("The server did not start.");
        }

        private static async Task AddProviderAsync(HttpClient http, string id, string type, string endpoint, bool enabled, CancellationToken token)
        {
            string body = "{\"Id\":\"" + id + "\",\"Name\":\"" + id + "\",\"Type\":\"" + type + "\",\"Endpoint\":\"" + endpoint + "\",\"ApiKey\":\"" + _ApiKey
                + "\",\"Model\":\"fake-model\",\"Enabled\":" + (enabled ? "true" : "false") + ",\"HealthCheckEnabled\":false}";
            Reply reply = await SendAsync(http, "/v1/model", body, false, token).ConfigureAwait(false);
            Equal(201, reply.StatusCode, "Adding provider failed: " + reply.Body);
        }

        private static string ChatBody(string providerId)
        {
            return "{\"DatabaseId\":\"long_db\",\"ProviderId\":\"" + providerId + "\",\"Messages\":[{\"Role\":\"user\",\"Content\":\"Say hello.\"}]}";
        }

        private static async Task<Reply> SendAsync(HttpClient http, string path, string body, bool acceptEvents, CancellationToken token)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, path);
            if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            if (acceptEvents) request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            using HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false);
            string content = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return new Reply((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType, content);
        }

        private static JsonDocument ResultOf(string stream)
        {
            const string marker = "event: result\ndata: ";
            int start = stream.IndexOf(marker, StringComparison.Ordinal);
            True(start >= 0, "The stream has no result event: " + stream);
            start += marker.Length;
            return JsonDocument.Parse(stream.Substring(start, stream.IndexOf('\n', start) - start));
        }

        private static int CountOf(string text, string value)
        {
            return text.Split(value).Length - 1;
        }

        private static int FreePort()
        {
            using TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private static void Equal<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new InvalidOperationException(message + " Expected: " + expected + ", actual: " + actual + ".");
        }

        private static void True(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Contains(string text, string expected, string message)
        {
            True(text != null && text.Contains(expected, StringComparison.Ordinal), message + " Actual: " + text);
        }

        private static void DoesNotContain(string text, string unexpected, string message)
        {
            True(text == null || !text.Contains(unexpected, StringComparison.Ordinal), message);
        }

        #endregion
    }
}
