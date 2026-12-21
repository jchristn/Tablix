namespace Tablix.Server.Handlers
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PolyPrompt.Clients;
    using PolyPrompt.Models;
    using WatsonWebserver.Core;
    using SyslogLogging;
    using Tablix.Core.Enums;
    using Tablix.Core.Helpers;
    using Tablix.Core.Models;
    using Tablix.Core.Observability;
    using Tablix.Core.Persistence;
    using Tablix.Core.Settings;
    using Tablix.Server.Observability;
    using Tablix.Server.Services;
    using ApiErrorResponse = Tablix.Core.Models.ApiErrorResponse;

    /// <summary>
    /// REST handlers for persisted model provider management.
    /// </summary>
    public class ModelProviderHandler
    {
        // Each call sets its own timeout from the provider settings.
        private static readonly HttpClient _HttpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        private readonly SettingsManager _SettingsManager;
        private readonly DatabaseDriverBase _Persistence;
        private readonly LoggingModule _Logging;
        private readonly ModelProviderHealthCheckService _HealthChecks;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settingsManager">Settings manager.</param>
        /// <param name="persistence">Persistence driver.</param>
        /// <param name="logging">Logging module.</param>
        /// <param name="healthChecks">Model provider health check service.</param>
        public ModelProviderHandler(SettingsManager settingsManager, DatabaseDriverBase persistence, LoggingModule logging, ModelProviderHealthCheckService healthChecks = null)
        {
            _SettingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _Persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
            _Logging = logging ?? new LoggingModule();
            _HealthChecks = healthChecks;
        }

        /// <summary>
        /// List model providers.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Paginated provider summaries.</returns>
        public async Task<object> ListProvidersAsync(ApiRequest req)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            ReadEnumerationQuery(req, out int maxResults, out int skip, out string filter, out bool? enabled);

            long totalRecords = await _Persistence.ModelProviders.CountAsync(filter, enabled, req.CancellationToken).ConfigureAwait(false);
            List<ModelProviderSettings> providers = await _Persistence.ModelProviders.EnumerateAsync(maxResults, skip, filter, enabled, req.CancellationToken).ConfigureAwait(false);
            List<ModelProviderSummary> summaries = providers.Select(ToSummary).Where(summary => summary != null).ToList();
            long remaining = Math.Max(0, totalRecords - skip - summaries.Count);
            stopwatch.Stop();

            return new EnumerationResult<ModelProviderSummary>
            {
                Success = true,
                MaxResults = maxResults,
                Skip = skip,
                TotalRecords = totalRecords,
                RecordsRemaining = remaining,
                EndOfResults = remaining == 0,
                NextSkip = remaining == 0 ? null : (int?)(skip + summaries.Count),
                TotalMs = stopwatch.Elapsed.TotalMilliseconds,
                Objects = summaries
            };
        }

        /// <summary>
        /// Read one model provider.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Redacted provider details.</returns>
        public async Task<object> GetProviderAsync(ApiRequest req)
        {
            string id = req.Parameters["id"];
            ModelProviderSettings provider = await _Persistence.ModelProviders.ReadAsync(id, req.CancellationToken).ConfigureAwait(false);
            if (provider == null)
            {
                req.Http.Response.StatusCode = 404;
                return new ApiErrorResponse(ApiErrorEnum.NotFound, "Provider '" + id + "' not found.");
            }

            return ToRead(provider);
        }

        /// <summary>
        /// List model provider health statuses.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Health statuses.</returns>
        public async Task<object> ListProviderHealthAsync(ApiRequest req)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            if (_HealthChecks != null)
                return _HealthChecks.GetAllHealthStatuses();

            List<ModelProviderSettings> providers = await _Persistence.ModelProviders.EnumerateAsync(1000, 0, null, null, req.CancellationToken).ConfigureAwait(false);
            return providers.Select(CreateInitialHealthStatus).Where(status => status != null).ToList();
        }

        /// <summary>
        /// Read one model provider health status.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Health status.</returns>
        public async Task<object> GetProviderHealthAsync(ApiRequest req)
        {
            string id = req.Parameters["id"];
            ModelProviderSettings provider = await _Persistence.ModelProviders.ReadAsync(id, req.CancellationToken).ConfigureAwait(false);
            if (provider == null)
            {
                req.Http.Response.StatusCode = 404;
                return new ApiErrorResponse(ApiErrorEnum.NotFound, "Provider '" + id + "' not found.");
            }

            EndpointHealthStatus status = _HealthChecks?.GetHealthStatus(id);
            if (status == null && _HealthChecks != null)
            {
                _HealthChecks.OnProviderSaved(provider);
                status = _HealthChecks.GetHealthStatus(id);
            }

            return status ?? CreateInitialHealthStatus(provider);
        }

        /// <summary>
        /// Create a model provider.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Created provider summary.</returns>
        public async Task<object> AddProviderAsync(ApiRequest req)
        {
            ModelProviderUpdate request = req.GetData<ModelProviderUpdate>();
            if (request == null)
            {
                req.Http.Response.StatusCode = 400;
                return new ApiErrorResponse(ApiErrorEnum.BadRequest, "Request body is required.");
            }

            try
            {
                ModelProviderSettings provider = ToSettings(request);
                ModelProviderSettings created = await _Persistence.ModelProviders.CreateAsync(provider, req.CancellationToken).ConfigureAwait(false);
                _HealthChecks?.OnProviderSaved(created);
                await RepairDefaultProviderIdAsync(req.CancellationToken).ConfigureAwait(false);
                req.Http.Response.StatusCode = 201;
                return ToSummary(created);
            }
            catch (InvalidOperationException ex)
            {
                req.Http.Response.StatusCode = 409;
                return new ApiErrorResponse(ApiErrorEnum.Conflict, Sanitize(ex.Message, request.ApiKey));
            }
            catch (ArgumentException ex)
            {
                req.Http.Response.StatusCode = 400;
                return new ApiErrorResponse(ApiErrorEnum.BadRequest, Sanitize(ex.Message, request.ApiKey));
            }
        }

        /// <summary>
        /// Update a model provider.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Updated provider summary.</returns>
        public async Task<object> UpdateProviderAsync(ApiRequest req)
        {
            string id = req.Parameters["id"];
            ModelProviderUpdate request = req.GetData<ModelProviderUpdate>();
            if (request == null)
            {
                req.Http.Response.StatusCode = 400;
                return new ApiErrorResponse(ApiErrorEnum.BadRequest, "Request body is required.");
            }

            request.Id = id;
            ModelProviderSettings existing = await _Persistence.ModelProviders.ReadAsync(id, req.CancellationToken).ConfigureAwait(false);
            if (existing == null)
            {
                req.Http.Response.StatusCode = 404;
                return new ApiErrorResponse(ApiErrorEnum.NotFound, "Provider '" + id + "' not found.");
            }

            ModelProviderSettings provider = ToSettings(request);
            if (request.ClearApiKey)
                provider.ApiKey = null;
            else if (String.IsNullOrEmpty(request.ApiKey))
                provider.ApiKey = existing.ApiKey;

            ModelProviderSettings updated = await _Persistence.ModelProviders.UpdateAsync(provider, true, req.CancellationToken).ConfigureAwait(false);
            _HealthChecks?.OnProviderSaved(updated);
            await RepairDefaultProviderIdAsync(req.CancellationToken).ConfigureAwait(false);
            return ToSummary(updated);
        }

        /// <summary>
        /// Delete a model provider.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Null response.</returns>
        public async Task<object> DeleteProviderAsync(ApiRequest req)
        {
            string id = req.Parameters["id"];
            bool deleted = await _Persistence.ModelProviders.DeleteAsync(id, req.CancellationToken).ConfigureAwait(false);
            if (!deleted)
            {
                req.Http.Response.StatusCode = 404;
                return new ApiErrorResponse(ApiErrorEnum.NotFound, "Provider '" + id + "' not found.");
            }

            await RepairDefaultProviderIdAsync(req.CancellationToken).ConfigureAwait(false);
            _HealthChecks?.OnProviderDeleted(id);
            req.Http.Response.StatusCode = 204;
            return null;
        }

        /// <summary>
        /// Test a saved model provider.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Connectivity test result.</returns>
        public async Task<object> TestSavedProviderAsync(ApiRequest req)
        {
            string id = req.Parameters["id"];
            ModelProviderSettings provider = await _Persistence.ModelProviders.ReadAsync(id, req.CancellationToken).ConfigureAwait(false);
            if (provider == null)
            {
                req.Http.Response.StatusCode = 404;
                return new ApiErrorResponse(ApiErrorEnum.NotFound, "Provider '" + id + "' not found.");
            }

            return await TestProviderAsync(provider, req.CancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Test unsaved model provider settings.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Connectivity test result.</returns>
        public async Task<object> TestProviderRequestAsync(ApiRequest req)
        {
            ProviderConnectivityTestRequest request = req.GetData<ProviderConnectivityTestRequest>();
            if (request == null || request.Provider == null)
            {
                req.Http.Response.StatusCode = 400;
                return new ApiErrorResponse(ApiErrorEnum.BadRequest, "Provider settings are required.");
            }

            ModelProviderSettings provider = await ResolveProviderForTestAsync(request.Provider, req.CancellationToken).ConfigureAwait(false);
            return await TestProviderAsync(provider, req.CancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Load a saved provider's model into memory so that the first chat request does not wait for it.
        /// Only Ollama loads models on request; for other provider types nothing is sent.
        /// </summary>
        /// <param name="req">REST request.</param>
        /// <returns>Load result.</returns>
        public async Task<object> LoadModelAsync(ApiRequest req)
        {
            string id = req.Parameters["id"];
            ModelProviderSettings provider = await _Persistence.ModelProviders.ReadAsync(id, req.CancellationToken).ConfigureAwait(false);
            if (provider == null)
            {
                req.Http.Response.StatusCode = 404;
                return new ApiErrorResponse(ApiErrorEnum.NotFound, "Provider '" + id + "' not found.");
            }

            if (!provider.Enabled)
            {
                req.Http.Response.StatusCode = 409;
                return new ApiErrorResponse(ApiErrorEnum.Conflict, "Provider '" + id + "' is disabled.");
            }

            ModelLoadResponse result = new ModelLoadResponse
            {
                ProviderId = provider.Id,
                Model = provider.Model,
                Supported = provider.Type == ModelProviderTypeEnum.Ollama
            };

            if (!result.Supported)
            {
                result.Message = "This provider type does not load models on request.";
                return result;
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                await LoadOllamaModelAsync(provider, req.CancellationToken).ConfigureAwait(false);
                result.Success = true;
                result.Message = "Model is loaded.";
            }
            catch (Exception ex) when (!req.CancellationToken.IsCancellationRequested)
            {
                result.Error = ex is OperationCanceledException
                    ? "The model did not load within " + provider.RequestTimeoutMs + " ms."
                    : Sanitize(ex.Message, provider.ApiKey);
                _Logging.Warn("[ModelProviderHandler] could not load the model of provider '" + provider.Id + "': " + result.Error);
            }

            result.TotalMs = stopwatch.Elapsed.TotalMilliseconds;
            return result;
        }

        private static async Task LoadOllamaModelAsync(ModelProviderSettings provider, CancellationToken token)
        {
            using ModelCallScope modelCall = ModelCallScope.Start(provider, TelemetryNames.ModelOperationModelLoad);
            try
            {
                if (String.IsNullOrWhiteSpace(provider.Endpoint)) throw new ArgumentException("Provider endpoint is required.");
                if (String.IsNullOrWhiteSpace(provider.Model)) throw new ArgumentException("Provider model is required.");

                // A chat request without messages makes Ollama load the model and return without generating anything.
                using HttpRequestMessage request = new HttpRequestMessage(System.Net.Http.HttpMethod.Post, provider.Endpoint.TrimEnd('/') + "/api/chat");
                request.Content = new StringContent(
                    JsonSerializer.Serialize(new Dictionary<string, object> { ["model"] = provider.Model, ["messages"] = Array.Empty<object>(), ["stream"] = false }),
                    Encoding.UTF8,
                    "application/json");
                if (!String.IsNullOrWhiteSpace(provider.ApiKey))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);

                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(provider.RequestTimeoutMs);
                using HttpResponseMessage response = await _HttpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    modelCall.Complete(true, provider.Model, (int)response.StatusCode, null, 0, null);
                    return;
                }

                string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                string error = DescribeOllamaError((int)response.StatusCode, body);
                modelCall.Complete(false, provider.Model, (int)response.StatusCode, null, 0, error);
                throw new HttpRequestException(error);
            }
            catch (Exception ex)
            {
                modelCall.Complete(ex);
                throw;
            }
        }

        private static string DescribeOllamaError(int statusCode, string body)
        {
            string detail = body?.Trim();
            try
            {
                using JsonDocument document = JsonDocument.Parse(detail ?? String.Empty);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("error", out JsonElement error)
                    && error.ValueKind == JsonValueKind.String)
                    detail = error.GetString();
            }
            catch (JsonException)
            {
                // A proxy in front of Ollama may answer with HTML or plain text.
            }

            if (String.IsNullOrEmpty(detail)) return "HTTP " + statusCode + ".";
            return "HTTP " + statusCode + ": " + (detail.Length > 500 ? detail.Substring(0, 500) : detail);
        }

        private async Task<ModelProviderSettings> ResolveProviderForTestAsync(ModelProviderSettings provider, CancellationToken token)
        {
            if (provider == null) throw new ArgumentNullException(nameof(provider));
            if (!String.IsNullOrWhiteSpace(provider.ApiKey) || String.IsNullOrWhiteSpace(provider.Id)) return provider;

            ModelProviderSettings existing = await _Persistence.ModelProviders.ReadAsync(provider.Id, token).ConfigureAwait(false);
            if (existing == null || String.IsNullOrWhiteSpace(existing.ApiKey)) return provider;

            provider.ApiKey = existing.ApiKey;
            return provider;
        }

        private async Task<ProviderConnectivityTestResponse> TestProviderAsync(ModelProviderSettings provider, CancellationToken token)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            ProviderConnectivityTestResponse result = new ProviderConnectivityTestResponse
            {
                ProviderId = provider.Id,
                Model = provider.Model
            };

            try
            {
                if (String.IsNullOrWhiteSpace(provider.Endpoint))
                    throw new ArgumentException("Provider endpoint is required.");
                if (String.IsNullOrWhiteSpace(provider.Model))
                    throw new ArgumentException("Provider model is required.");

                using CompletionClientBase client = CreateClient(provider);
                CompletionOptions options = new CompletionOptions
                {
                    SystemPrompt = "Reply with the single word OK."
                };
                ChatResponse response;
                using (ModelCallScope modelCall = ModelCallScope.Start(provider, TelemetryNames.ModelOperationConnectivityTest))
                {
                    try
                    {
                        response = await client.ChatAsync("Reply with the single word OK.", options, token).ConfigureAwait(false);
                        modelCall.Complete(response.Success, response.Model, response.StatusCode, response.Usage, 0, response.Error);
                    }
                    catch (Exception ex)
                    {
                        modelCall.Complete(ex);
                        throw;
                    }
                }

                stopwatch.Stop();

                result.Success = response.Success;
                result.TotalMs = stopwatch.Elapsed.TotalMilliseconds;
                result.Message = response.Success ? "Provider returned a response." : null;
                result.Error = response.Success ? null : Sanitize(response.Error ?? "Provider test failed.", provider.ApiKey);
                return result;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                result.Success = false;
                result.TotalMs = stopwatch.Elapsed.TotalMilliseconds;
                result.Error = Sanitize(ex.Message, provider.ApiKey);
                return result;
            }
        }

        private CompletionClientBase CreateClient(ModelProviderSettings provider)
        {
            CompletionClientBase client;
            if (provider.Type == ModelProviderTypeEnum.Gemini)
                client = new GeminiCompletionClient(provider.Endpoint, provider.ApiKey, _Logging);
            else if (provider.Type == ModelProviderTypeEnum.Ollama)
                client = new OllamaCompletionClient(provider.Endpoint, provider.ApiKey, _Logging);
            else
                client = new OpenAiCompletionClient(provider.Endpoint, provider.ApiKey, _Logging);

            if (!String.IsNullOrWhiteSpace(provider.Model)) client.Model = provider.Model;
            client.TimeoutMs = provider.RequestTimeoutMs;
            if (provider.Temperature.HasValue) client.Defaults.Temperature = provider.Temperature.Value;
            if (provider.TopP.HasValue) client.Defaults.TopP = provider.TopP.Value;
            if (provider.MaxTokens.HasValue) client.Defaults.MaxTokens = provider.MaxTokens.Value;
            return client;
        }

        private ModelProviderRead ToRead(ModelProviderSettings provider)
        {
            ModelProviderSettings.ApplyHealthCheckDefaults(provider);
            return new ModelProviderRead
            {
                Id = provider.Id,
                Name = provider.Name,
                Type = provider.Type,
                Endpoint = provider.Endpoint,
                ApiKey = null,
                HasApiKey = !String.IsNullOrEmpty(provider.ApiKey),
                Model = provider.Model,
                SystemPrompt = provider.SystemPrompt,
                Enabled = provider.Enabled,
                DefaultStreaming = provider.DefaultStreaming,
                SupportsNativeToolCalls = provider.SupportsNativeToolCalls,
                UseNativeToolCalls = provider.UseNativeToolCalls,
                SupportsStrictJson = provider.SupportsStrictJson,
                ToolCapabilityNote = provider.ToolCapabilityNote,
                Temperature = provider.Temperature,
                TopP = provider.TopP,
                MaxTokens = provider.MaxTokens,
                RequestTimeoutMs = provider.RequestTimeoutMs,
                MaxConcurrentRequests = provider.MaxConcurrentRequests,
                HealthCheckEnabled = provider.HealthCheckEnabled,
                HealthCheckUrl = provider.HealthCheckUrl,
                HealthCheckMethod = provider.HealthCheckMethod,
                HealthCheckIntervalMs = provider.HealthCheckIntervalMs,
                HealthCheckTimeoutMs = provider.HealthCheckTimeoutMs,
                HealthCheckExpectedStatusCode = provider.HealthCheckExpectedStatusCode,
                HealthyThreshold = provider.HealthyThreshold,
                UnhealthyThreshold = provider.UnhealthyThreshold,
                HealthCheckUseAuth = provider.HealthCheckUseAuth,
                Health = _HealthChecks?.GetHealthStatus(provider.Id) ?? CreateInitialHealthStatus(provider)
            };
        }

        private static ModelProviderSettings ToSettings(ModelProviderUpdate request)
        {
            return new ModelProviderSettings
            {
                Id = request.Id,
                Name = request.Name,
                Type = request.Type,
                Endpoint = request.Endpoint,
                ApiKey = request.ClearApiKey ? null : request.ApiKey,
                Model = request.Model,
                SystemPrompt = request.SystemPrompt,
                Enabled = request.Enabled,
                DefaultStreaming = request.DefaultStreaming,
                SupportsNativeToolCalls = request.SupportsNativeToolCalls,
                UseNativeToolCalls = request.UseNativeToolCalls,
                SupportsStrictJson = request.SupportsStrictJson,
                ToolCapabilityNote = request.ToolCapabilityNote,
                Temperature = request.Temperature,
                TopP = request.TopP,
                MaxTokens = request.MaxTokens,
                RequestTimeoutMs = request.RequestTimeoutMs,
                MaxConcurrentRequests = request.MaxConcurrentRequests,
                HealthCheckEnabled = request.HealthCheckEnabled,
                HealthCheckUrl = request.HealthCheckUrl,
                HealthCheckMethod = request.HealthCheckMethod,
                HealthCheckIntervalMs = request.HealthCheckIntervalMs,
                HealthCheckTimeoutMs = request.HealthCheckTimeoutMs,
                HealthCheckExpectedStatusCode = request.HealthCheckExpectedStatusCode,
                HealthyThreshold = request.HealthyThreshold,
                UnhealthyThreshold = request.UnhealthyThreshold,
                HealthCheckUseAuth = request.HealthCheckUseAuth
            };
        }

        private ModelProviderSummary ToSummary(ModelProviderSettings provider)
        {
            ModelProviderSummary summary = ModelProviderSummary.From(provider);
            if (summary != null)
                summary.Health = _HealthChecks?.GetHealthStatus(provider.Id) ?? CreateInitialHealthStatus(provider);
            return summary;
        }

        private static EndpointHealthStatus CreateInitialHealthStatus(ModelProviderSettings provider)
        {
            if (provider == null) return null;
            ModelProviderSettings.ApplyHealthCheckDefaults(provider);

            return EndpointHealthStatus.FromState(new EndpointHealthState
            {
                EndpointId = provider.Id,
                EndpointName = provider.Name ?? provider.Id,
                HealthCheckEnabled = provider.Enabled && provider.HealthCheckEnabled,
                IsHealthy = true
            });
        }

        private async Task RepairDefaultProviderIdAsync(CancellationToken token)
        {
            TablixSettings settings = _SettingsManager.Settings;
            ModelProviderSettings currentDefault = null;
            if (!String.IsNullOrWhiteSpace(settings.Chat.DefaultProviderId))
                currentDefault = await _Persistence.ModelProviders.ReadAsync(settings.Chat.DefaultProviderId, token).ConfigureAwait(false);

            if (currentDefault != null && currentDefault.Enabled)
                return;

            List<ModelProviderSettings> enabledProviders = await _Persistence.ModelProviders.EnumerateAsync(1000, 0, null, true, token).ConfigureAwait(false);
            string replacementProviderId = enabledProviders.Count > 0 ? enabledProviders[0].Id : null;
            if (String.Equals(settings.Chat.DefaultProviderId, replacementProviderId, StringComparison.OrdinalIgnoreCase))
                return;

            settings.Chat.DefaultProviderId = replacementProviderId;
            _SettingsManager.UpdateSettings(settings);
        }

        private static void ReadEnumerationQuery(ApiRequest req, out int maxResults, out int skip, out string filter, out bool? enabled)
        {
            maxResults = 100;
            skip = 0;
            filter = req.Http.Request.Query.Elements.Get("filter");
            enabled = null;

            string maxResultsStr = req.Http.Request.Query.Elements.Get("maxResults");
            if (!String.IsNullOrEmpty(maxResultsStr) && Int32.TryParse(maxResultsStr, out int parsedMax))
                maxResults = Math.Clamp(parsedMax, 1, 1000);

            string skipStr = req.Http.Request.Query.Elements.Get("skip");
            if (!String.IsNullOrEmpty(skipStr) && Int32.TryParse(skipStr, out int parsedSkip))
                skip = Math.Max(parsedSkip, 0);

            string enabledStr = req.Http.Request.Query.Elements.Get("enabled");
            if (!String.IsNullOrEmpty(enabledStr) && Boolean.TryParse(enabledStr, out bool parsedEnabled))
                enabled = parsedEnabled;
        }

        private static string Sanitize(string message, string apiKey)
        {
            string sanitized = message ?? String.Empty;
            if (!String.IsNullOrEmpty(apiKey))
                sanitized = sanitized.Replace(apiKey, "[redacted]", StringComparison.Ordinal);
            return sanitized;
        }
    }
}
