namespace Tablix.Server
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;
    using Voltaic.Core;
    using Voltaic.Mcp;
    using Tablix.Core.Enums;
    using Tablix.Core.Helpers;
    using Tablix.Core.Models;
    using Tablix.Core.Observability;
    using Tablix.Core.Persistence;
    using Tablix.Core.Settings;
    using Tablix.Server.Handlers;
    using Tablix.Server.Mcp;
    using Tablix.Server.Observability;
    using Tablix.Server.Services;
    using Constants = Tablix.Core.Helpers.Constants;
    using ApiErrorResponse = Tablix.Core.Models.ApiErrorResponse;
    using LoggingSettings = Tablix.Core.Settings.LoggingSettings;

    /// <summary>
    /// Main Tablix server.
    /// </summary>
    public class TablixServer
    {
        #region Public-Members

        /// <summary>
        /// The telemetry host, available after <see cref="StartAsync"/> begins. Null before start and after stop.
        /// </summary>
        public TelemetryHost Telemetry
        {
            get { return _Telemetry; }
        }

        #endregion

        #region Private-Members

        private static readonly object _OpenApiInitializationLock = new object();
        private readonly string _SettingsFilename;
        private readonly string _Header = "[TablixServer] ";
        private SettingsManager _SettingsManager;
        private DatabaseDriverBase _Persistence;
        private LoggingModule _Logging;
        private CrawlCache _CrawlCache;
        private Webserver _RestServer;
        private McpHttpServer _McpServer;
        private DatabaseHandler _DatabaseHandler;
        private ChatHandler _ChatHandler;
        private ModelProviderHandler _ModelProviderHandler;
        private ModelProviderHealthCheckService _ModelProviderHealthChecks;
        private SetupHandler _SetupHandler;
        private SettingsHandler _SettingsHandler;
        private TelemetryHost _Telemetry;
        private DateTime _StartTimeUtc;
        private Task _McpTask = null;
        private Task _InitialCrawlTask = null;
        private CancellationTokenSource _RunTokenSource = null;
        private bool _Started = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settingsFilename">Path to settings file.</param>
        public TablixServer(string settingsFilename)
        {
            _SettingsFilename = settingsFilename ?? Constants.SettingsFilename;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the server.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        public async Task StartAsync(CancellationToken token = default)
        {
            if (_Started) throw new InvalidOperationException("Tablix server is already started.");

            _RunTokenSource = CancellationTokenSource.CreateLinkedTokenSource(token);
            CancellationToken runToken = _RunTokenSource.Token;
            _StartTimeUtc = DateTime.UtcNow;
            Welcome();
            InitializeSettings();
            InitializeTelemetry();

            // The startup span is a root trace of its own. It is detached from Activity.Current before listeners and
            // background loops start, so request and background traces never inherit it as their parent.
            Activity startup = TablixTracing.StartWithParent(TelemetryNames.SpanStartup, ActivityKind.Internal, default);
            ActivityContext startupContext = startup?.Context ?? default;
            try
            {
                await RunStartupStageAsync(startup, "persistence", () => InitializePersistenceAsync(runToken)).ConfigureAwait(false);
                await RunStartupStageAsync(startup, "logging", () => { InitializeLogging(); return Task.CompletedTask; }).ConfigureAwait(false);

                _Logging.Info(_Header + "starting Tablix v" + Constants.ProductVersion);
                if (_Telemetry.IsRunning)
                    _Logging.Info(_Header + "telemetry export enabled" + (_Telemetry.PrometheusUrl != null ? ", Prometheus metrics at " + _Telemetry.PrometheusUrl : String.Empty));
                else
                    _Logging.Info(_Header + _Telemetry.StatusMessage);

                Activity.Current = null;
                await RunStartupStageAsync(startup, "crawl_cache", () => { InitializeCrawlCache(); return Task.CompletedTask; }).ConfigureAwait(false);
                await RunStartupStageAsync(startup, "health_checks", () => InitializeModelProviderHealthChecksAsync(runToken)).ConfigureAwait(false);
                await RunStartupStageAsync(startup, "rest", () => { InitializeRest(); return Task.CompletedTask; }).ConfigureAwait(false);
                await RunStartupStageAsync(startup, "mcp", () => { InitializeMcp(); return Task.CompletedTask; }).ConfigureAwait(false);
                InitializeTelemetryState();

                // Start REST
                _RestServer.Start(runToken);
                string restUrl = "http://" + _SettingsManager.Settings.Rest.Hostname + ":" + _SettingsManager.Settings.Rest.Port;
                _Logging.Info(_Header + "REST API available at " + restUrl);
                _Logging.Info(_Header + "Swagger UI available at " + restUrl + "/swagger");

                // Start MCP
                _McpTask = Task.Run(() => _McpServer.StartAsync(runToken), runToken);
                _Logging.Info(_Header + "MCP server available at http://" + _SettingsManager.Settings.Rest.Hostname + ":" + _SettingsManager.Settings.Rest.McpPort + "/mcp");

                StartInitialCrawl(startupContext, runToken);
                _Started = true;
                TablixTracing.SetSuccess(startup);
            }
            catch (Exception ex)
            {
                TablixTracing.RecordException(startup, ex);
                TablixMetrics.RecordError(TelemetryNames.ComponentLifecycle, ex);
                throw;
            }
            finally
            {
                TablixTracing.StopDetached(startup);
                Activity.Current = null;
            }
        }

        /// <summary>
        /// Stop the server and release managed resources.
        /// </summary>
        public async Task StopAsync()
        {
            _Logging?.Info(_Header + "stopping server services");

            try
            {
                _RunTokenSource?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            if (_RestServer != null)
            {
                try
                {
                    if (_RestServer.IsListening) _RestServer.Stop();
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                finally
                {
                    _RestServer.Dispose();
                    _RestServer = null;
                }
            }

            if (_McpServer != null)
            {
                try
                {
                    _McpServer.Stop();
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "MCP server stop failed: " + ex.Message);
                }

                await AwaitBackgroundTaskAsync(_McpTask, "MCP server").ConfigureAwait(false);

                try
                {
                    _McpServer.Dispose();
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "MCP server dispose failed: " + ex.Message);
                }
                finally
                {
                    _McpServer = null;
                }
            }

            await AwaitBackgroundTaskAsync(_InitialCrawlTask, "initial background crawl").ConfigureAwait(false);

            if (_ModelProviderHealthChecks != null)
            {
                try
                {
                    await _ModelProviderHealthChecks.StopAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "model provider health checks stop failed: " + ex.Message);
                }

                _ModelProviderHealthChecks.Dispose();
                _ModelProviderHealthChecks = null;
            }

            _Persistence?.Dispose();
            _Persistence = null;

            _RunTokenSource?.Dispose();
            _RunTokenSource = null;
            _McpTask = null;
            _InitialCrawlTask = null;
            _Started = false;

            ClearTelemetryState();
            _Telemetry?.Dispose();
            _Telemetry = null;
        }

        #endregion

        #region Private-Methods

        private void Welcome()
        {
            Console.WriteLine(
                Constants.Logo + Environment.NewLine +
                Environment.NewLine +
                "Tablix v" + Constants.ProductVersion + Environment.NewLine +
                "Database discovery and query platform" +
                Environment.NewLine);
        }

        private void InitializeSettings()
        {
            _SettingsManager = new SettingsManager(_SettingsFilename);
            Console.WriteLine("Settings loaded from " + _SettingsFilename);
        }

        private void InitializeTelemetry()
        {
            _Telemetry = TelemetryHost.Start(_SettingsManager.Settings.Telemetry);
        }

        private void InitializeTelemetryState()
        {
            _Telemetry?.AttachLogging(_Logging);

            CrawlCache crawlCache = _CrawlCache;
            TablixMetrics.CrawlCacheCountsProvider = () => crawlCache.GetCounts();

            ModelProviderHealthCheckService healthChecks = _ModelProviderHealthChecks;
            TablixMetrics.ProviderHealthCountsProvider = () => healthChecks.GetHealthCounts();

            SettingsManager settingsManager = _SettingsManager;
            TablixMetrics.ConfigFlagsProvider = () =>
            {
                TablixSettings current = settingsManager.Settings;
                return new Dictionary<string, bool>(StringComparer.Ordinal)
                {
                    ["chat_enabled"] = current.Chat.Enabled,
                    ["chat_default_streaming"] = current.Chat.DefaultStreaming,
                    ["chat_context_updates"] = current.Chat.Tools.AllowContextUpdates,
                    ["prompt_retry_after_schema_refresh"] = current.Chat.PromptProcessing.RetryAfterSchemaRefresh,
                    ["rest_ssl"] = current.Rest.Ssl,
                    ["telemetry_otlp"] = current.Telemetry.OtlpEnable,
                    ["telemetry_prometheus"] = current.Telemetry.PrometheusEnable,
                    ["telemetry_loki"] = current.Telemetry.LokiEnable
                };
            };
        }

        private static void ClearTelemetryState()
        {
            TablixMetrics.CrawlCacheCountsProvider = null;
            TablixMetrics.ProviderHealthCountsProvider = null;
            TablixMetrics.ConfigFlagsProvider = null;
        }

        private static async Task RunStartupStageAsync(Activity startup, string stage, Func<Task> action)
        {
            Activity activity = TablixTracing.StartDetachedChild(TablixTracing.StageSpanName(stage), startup);
            try
            {
                // Scoped to this async method: work inside the stage nests under the stage span.
                if (activity != null) Activity.Current = activity;
                await action().ConfigureAwait(false);
                TablixTracing.SetSuccess(activity);
            }
            catch (Exception ex)
            {
                TablixTracing.RecordException(activity, ex);
                throw;
            }
            finally
            {
                TablixTracing.StopDetached(activity);
            }
        }

        private async Task InitializePersistenceAsync(CancellationToken token)
        {
            _Persistence = await PersistenceBootstrapper.InitializeAsync(_SettingsManager, token).ConfigureAwait(false);
            Console.WriteLine("Persistence initialized from " + _SettingsManager.Settings.Persistence.Filename);
        }

        private void InitializeLogging()
        {
            LoggingSettings logSettings = _SettingsManager.Settings.Logging;

            List<SyslogLogging.SyslogServer> syslogServers = new List<SyslogLogging.SyslogServer>();

            if (logSettings.Servers != null && logSettings.Servers.Count > 0)
            {
                foreach (Core.Settings.SyslogServer server in logSettings.Servers)
                {
                    syslogServers.Add(
                        new SyslogLogging.SyslogServer
                        {
                            Hostname = server.Hostname,
                            Port = server.Port
                        }
                    );

                    Console.WriteLine("| syslog://" + server.Hostname + ":" + server.Port);
                }
            }

            if (syslogServers.Count > 0)
                _Logging = new LoggingModule(syslogServers);
            else
                _Logging = new LoggingModule();

            _Logging.Settings.EnableConsole = logSettings.ConsoleLogging;
            _Logging.Settings.EnableColors = logSettings.EnableColors;
            _Logging.Settings.MinimumSeverity = (Severity)logSettings.MinimumSeverity;

            if (logSettings.FileLogging)
            {
                if (!Directory.Exists(logSettings.LogDirectory))
                    Directory.CreateDirectory(logSettings.LogDirectory);

                _Logging.Settings.FileLogging = FileLoggingMode.FileWithDate;
                _Logging.Settings.LogFilename = Path.Combine(logSettings.LogDirectory, logSettings.LogFilename);
            }
        }

        private void InitializeCrawlCache()
        {
            _CrawlCache = new CrawlCache(
                logInfo: (msg) => _Logging.Info(_Header + msg),
                logWarn: (msg) => _Logging.Warn(_Header + msg)
            );
        }

        private async Task InitializeModelProviderHealthChecksAsync(CancellationToken token)
        {
            _ModelProviderHealthChecks = new ModelProviderHealthCheckService(_Persistence, _Logging);
            await _ModelProviderHealthChecks.RefreshProvidersAsync(token).ConfigureAwait(false);
            _ModelProviderHealthChecks.Start(token);
        }

        private async Task CrawlAllDatabasesAsync(ActivityContext startupContext)
        {
            // A background job is its own root trace, linked to the startup trace that scheduled it.
            using Activity batch = TablixTracing.StartWithParent(TelemetryNames.SpanCrawlBatch, ActivityKind.Internal, default, startupContext);
            TablixTracing.SetTag(batch, TelemetryNames.AttrTrigger, TelemetryNames.TriggerStartup);
            try
            {
                List<DatabaseEntry> databases = await _Persistence.DatabaseConnections.EnumerateAsync(1000, 0).ConfigureAwait(false);
                _Logging.Info(_Header + "crawling " + databases.Count + " configured database(s)");
                await _CrawlCache.CrawlAllAsync(databases, TelemetryNames.TriggerStartup).ConfigureAwait(false);
                await SaveStartupCrawlsAsync(databases).ConfigureAwait(false);
                TablixTracing.SetSuccess(batch);
            }
            catch (Exception ex)
            {
                TablixTracing.RecordException(batch, ex);
                TablixMetrics.RecordError(TelemetryNames.ComponentCrawl, ex);
                throw;
            }
        }

        private async Task SaveStartupCrawlsAsync(List<DatabaseEntry> databases)
        {
            foreach (DatabaseEntry entry in databases)
            {
                // A failed crawl is not saved, so a database that is briefly unreachable keeps its last good schema.
                DatabaseDetail detail = _CrawlCache.Get(entry.Id);
                if (detail == null || !detail.IsCrawled) continue;

                try
                {
                    await _Persistence.DatabaseMetadata.SaveCrawlAsync(detail).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "startup crawl of database '" + entry.Id + "' could not be saved: " + ex.Message);
                }
            }
        }

        private void StartInitialCrawl(ActivityContext startupContext, CancellationToken token)
        {
            _InitialCrawlTask = Task.Run(async () =>
            {
                try
                {
                    if (token.IsCancellationRequested) return;

                    await CrawlAllDatabasesAsync(startupContext).ConfigureAwait(false);
                    _Logging.Info(_Header + "initial background crawl complete");
                }
                catch (OperationCanceledException)
                {
                    _Logging.Info(_Header + "initial background crawl canceled");
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "initial background crawl failed: " + ex.Message);
                }
            }, token);
        }

        private void InitializeRest()
        {
            TablixSettings settings = _SettingsManager.Settings;

            WebserverSettings webserverSettings = new WebserverSettings(settings.Rest.Hostname, settings.Rest.Port, settings.Rest.Ssl);

            // Watson's built-in HTTP telemetry (request metrics and one server span per request) is the foundation for
            // the REST surface. Confirm it is on; the telemetry host subscribes to the "Watson" meter and source.
            // Watson's own in-process /metrics endpoint stays off because the telemetry host serves Prometheus.
            webserverSettings.Telemetry.Enable = true;
            webserverSettings.Telemetry.EnableMetrics = true;
            webserverSettings.Telemetry.EnableTraces = true;
            webserverSettings.Telemetry.PropagateContext = true;
            webserverSettings.Telemetry.Prometheus.Enable = false;
            _RestServer = new Webserver(webserverSettings, DefaultRestRouteAsync);
            Webserver rest = _RestServer;
            Dictionary<string, OpenApiSchemaMetadata> openApiSchemas = new Dictionary<string, OpenApiSchemaMetadata>();
            lock (_OpenApiInitializationLock)
            {
                OpenApiSchemaFactory.UseComponents(openApiSchemas);
                RegisterOpenApiComponents();
            }

            // OpenAPI
            rest.UseOpenApi(openApiSettings =>
            {
                openApiSettings.Info = new OpenApiInfo
                {
                    Title = "Tablix API",
                    Version = Constants.ProductVersion,
                    Description = "Database discovery and query platform."
                };
                openApiSettings.Tags = new List<OpenApiTag>
                {
                    new OpenApiTag { Name = "Database", Description = "Database management, crawl, and query operations" },
                    new OpenApiTag { Name = "Metadata", Description = "Persisted schema metadata, table, relationship, and crawl operations" },
                    new OpenApiTag { Name = "Models", Description = "Model provider management and connectivity checks" },
                    new OpenApiTag { Name = "Context", Description = "Database and table context management" },
                    new OpenApiTag { Name = "Setup", Description = "First-run setup wizard state" },
                    new OpenApiTag { Name = "Chat", Description = "Model-backed database chat operations" },
                    new OpenApiTag { Name = "Settings", Description = "Server settings operations" },
                    new OpenApiTag { Name = "Health", Description = "Health check endpoints" }
                };
                openApiSettings.SecuritySchemes = new Dictionary<string, WatsonWebserver.Core.OpenApi.OpenApiSecurityScheme>
                {
                    ["Bearer"] = new WatsonWebserver.Core.OpenApi.OpenApiSecurityScheme
                    {
                        Type = "http",
                        Scheme = "bearer",
                        BearerFormat = "token",
                        Description = "Bearer token authentication using an API key from tablix.json."
                    }
                };
                openApiSettings.Schemas = openApiSchemas;
            });

            // Authentication
            rest.Routes.AuthenticateApiRequest = async (HttpContextBase ctx) =>
            {
                string authHeader = ctx.Request.RetrieveHeaderValue(Constants.AuthorizationHeader);
                string token = null;

                if (!String.IsNullOrEmpty(authHeader) && authHeader.StartsWith(Constants.BearerPrefix, StringComparison.OrdinalIgnoreCase))
                    token = authHeader.Substring(Constants.BearerPrefix.Length).Trim();

                AuthResult result = new AuthResult();

                if (!String.IsNullOrEmpty(token) && settings.ApiKeys.Contains(token))
                {
                    result.AuthenticationResult = AuthenticationResultEnum.Success;
                    result.AuthorizationResult = AuthorizationResultEnum.Permitted;
                }
                else
                {
                    result.AuthenticationResult = AuthenticationResultEnum.Invalid;
                    result.AuthorizationResult = AuthorizationResultEnum.DeniedImplicit;
                }

                return result;
            };

            // Pre-routing: set JSON content type
            rest.Middleware.Add(async (HttpContextBase ctx, Func<Task> next) =>
            {
                ctx.Response.ContentType = Constants.JsonContentType;
                try
                {
                    await next().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await SendRestExceptionAsync(ctx, ex).ConfigureAwait(false);
                }
            });

            // Register handlers
            _DatabaseHandler = new DatabaseHandler(_SettingsManager, _Persistence, _CrawlCache);
            _ChatHandler = new ChatHandler(_SettingsManager, _Persistence, _CrawlCache, _Logging);
            _ModelProviderHandler = new ModelProviderHandler(_SettingsManager, _Persistence, _Logging, _ModelProviderHealthChecks);
            _SetupHandler = new SetupHandler(_Persistence);
            _SettingsHandler = new SettingsHandler(_SettingsManager, _Persistence);

            // Health (no auth)
            rest.Get("/", async (ApiRequest r) => new HealthStatusResponse { Name = Constants.ProductName, Version = Constants.ProductVersion, StartTimeUtc = _StartTimeUtc, Uptime = DateTime.UtcNow - _StartTimeUtc },
                api => api.WithTag("Health").WithSummary("Health check")
                    .WithResponse(200, OpenApiResponseMetadata.Json<HealthStatusResponse>("Health status")), false);

            rest.Head("/", async (ApiRequest r) => { r.Http.Response.StatusCode = 200; return null; },
                api => api.WithTag("Health").WithSummary("Health check (HEAD)")
                    .WithResponse(200, OpenApiResponseMetadata.NoContent("Health status headers")), false);

            rest.Get("/v1/setup", _SetupHandler.GetSetupAsync,
                api => api.WithTag("Setup").WithSummary("Read first-run setup wizard state")
                    .WithResponse(200, OpenApiResponseMetadata.Json<SetupStateRead>("Setup state"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Put<SetupStateUpdateRequest>("/v1/setup", _SetupHandler.UpdateSetupAsync,
                api => api.WithTag("Setup").WithSummary("Update first-run setup wizard state")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<SetupStateUpdateRequest>("Setup update", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<SetupStateRead>("Updated setup state"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post("/v1/setup/complete", _SetupHandler.CompleteSetupAsync,
                api => api.WithTag("Setup").WithSummary("Mark first-run setup complete")
                    .WithResponse(200, OpenApiResponseMetadata.Json<SetupStateRead>("Completed setup state"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post("/v1/setup/dismiss", _SetupHandler.DismissSetupAsync,
                api => api.WithTag("Setup").WithSummary("Dismiss first-run setup wizard without completing it")
                    .WithResponse(200, OpenApiResponseMetadata.Json<SetupStateRead>("Dismissed setup state"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/model", _ModelProviderHandler.ListProvidersAsync,
                api => api.WithTag("Models").WithSummary("List model providers")
                    .WithParameter(OpenApiParameterMetadata.Query<int>("maxResults", "Maximum results (1-1000)", false))
                    .WithParameter(OpenApiParameterMetadata.Query<int>("skip", "Records to skip", false))
                    .WithParameter(OpenApiParameterMetadata.Query("filter", "Filter by ID, name, endpoint, model, or type", false))
                    .WithParameter(OpenApiParameterMetadata.Query<bool>("enabled", "Filter by enabled state", false))
                    .WithResponse(200, OpenApiResponseMetadata.Json<EnumerationResult<ModelProviderSummary>>("Paginated model providers"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/model/health", _ModelProviderHandler.ListProviderHealthAsync,
                api => api.WithTag("Models").WithSummary("List model provider health statuses")
                    .WithResponse(200, OpenApiResponseMetadata.Json<List<EndpointHealthStatus>>("Model provider health statuses"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/model/{id}/health", _ModelProviderHandler.GetProviderHealthAsync,
                api => api.WithTag("Models").WithSummary("Read model provider health status")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Model provider ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<EndpointHealthStatus>("Model provider health status"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/model/{id}", _ModelProviderHandler.GetProviderAsync,
                api => api.WithTag("Models").WithSummary("Read model provider")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Model provider ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<ModelProviderRead>("Redacted provider details"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<ModelProviderUpdate>("/v1/model", _ModelProviderHandler.AddProviderAsync,
                api => api.WithTag("Models").WithSummary("Create model provider")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<ModelProviderUpdate>("Provider settings", true))
                    .WithResponse(201, OpenApiResponseMetadata.Json<ModelProviderSummary>("Created provider"))
                    .WithResponse(409, OpenApiResponseMetadata.Error("Provider conflict"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Put<ModelProviderUpdate>("/v1/model/{id}", _ModelProviderHandler.UpdateProviderAsync,
                api => api.WithTag("Models").WithSummary("Update model provider")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Model provider ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<ModelProviderUpdate>("Provider settings", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<ModelProviderSummary>("Updated provider"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Delete("/v1/model/{id}", _ModelProviderHandler.DeleteProviderAsync,
                api => api.WithTag("Models").WithSummary("Delete model provider")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Model provider ID"))
                    .WithResponse(204, OpenApiResponseMetadata.NoContent("Deleted"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<ProviderConnectivityTestRequest>("/v1/model/test", KeepAlive(_ModelProviderHandler.TestProviderRequestAsync),
                api => api.WithTag("Models").WithSummary("Test unsaved model provider settings")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<ProviderConnectivityTestRequest>("Provider settings to test", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<ProviderConnectivityTestResponse>("Connectivity result"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post("/v1/model/{id}/test", KeepAlive(_ModelProviderHandler.TestSavedProviderAsync),
                api => api.WithTag("Models").WithSummary("Test saved model provider")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Model provider ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<ProviderConnectivityTestResponse>("Connectivity result"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post("/v1/model/{id}/load", KeepAlive(_ModelProviderHandler.LoadModelAsync),
                api => api.WithTag("Models").WithSummary("Load a saved provider's model into memory, when the provider supports it")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Model provider ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<ModelLoadResponse>("Load result"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Provider not found"))
                    .WithResponse(409, OpenApiResponseMetadata.Error("Provider is disabled"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            // Database CRUD routes (require auth)
            rest.Get("/v1/database", _DatabaseHandler.ListDatabasesAsync,
                api => api.WithTag("Database").WithSummary("List all databases (paginated)")
                    .WithParameter(OpenApiParameterMetadata.Query<int>("maxResults", "Maximum results (1-1000)", false))
                    .WithParameter(OpenApiParameterMetadata.Query<int>("skip", "Records to skip", false))
                    .WithParameter(OpenApiParameterMetadata.Query("filter", "Filter by ID or name", false))
                    .WithResponse(200, OpenApiResponseMetadata.Json<EnumerationResult<DatabaseSummary>>("Paginated redacted database list"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/database/{id}", _DatabaseHandler.GetDatabaseAsync,
                api => api.WithTag("Database").WithSummary("Get database details")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseReadDetail>("Redacted database detail with geometry"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/database/{id}/tables", _DatabaseHandler.ListTablesAsync,
                api => api.WithTag("Metadata").WithSummary("List database tables (paginated)")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithParameter(OpenApiParameterMetadata.Query<int>("maxResults", "Maximum results (1-1000)", false))
                    .WithParameter(OpenApiParameterMetadata.Query<int>("skip", "Records to skip", false))
                    .WithParameter(OpenApiParameterMetadata.Query("filter", "Filter by table or schema name", false))
                    .WithParameter(OpenApiParameterMetadata.Query("schema", "Filter by schema name", false))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseTableListResult>("Paginated table list"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/database/{id}/relationships", _DatabaseHandler.ListRelationshipsAsync,
                api => api.WithTag("Metadata").WithSummary("List database relationships (paginated)")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithParameter(OpenApiParameterMetadata.Query<int>("maxResults", "Maximum results (1-1000)", false))
                    .WithParameter(OpenApiParameterMetadata.Query<int>("skip", "Records to skip", false))
                    .WithParameter(OpenApiParameterMetadata.Query("filter", "Filter by table, column, or constraint name", false))
                    .WithParameter(OpenApiParameterMetadata.Query("schema", "Filter by source or target schema", false))
                    .WithParameter(OpenApiParameterMetadata.Query<bool>("includeInferred", "Include inferred relationship candidates derived from column and table names", false))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseRelationshipListResult>("Paginated relationship list"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/database/{id}/intelligence", _DatabaseHandler.GetIntelligenceAsync,
                api => api.WithTag("Intelligence").WithSummary("Get domain intelligence, relationship candidates, ambiguity signals, context quality, and agent pack")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithParameter(OpenApiParameterMetadata.Query<bool>("includeAgentPack", "Include markdown agent pack in the response", false))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseIntelligenceResponse>("Database intelligence"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/database/{id}/agent-pack", _DatabaseHandler.GetAgentPackAsync,
                api => api.WithTag("Intelligence").WithSummary("Get MCP-ready agent instructions for one database")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<AgentPackResponse>("Agent pack"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/database/{id}/table-context", _DatabaseHandler.ListTableContextsAsync,
                api => api.WithTag("Context").WithSummary("List table contexts for a database")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<List<TableContextRead>>("Table contexts"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/database/{id}/table-context/{tableId}", _DatabaseHandler.GetTableContextAsync,
                api => api.WithTag("Context").WithSummary("Read table context")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithParameter(OpenApiParameterMetadata.Path("tableId", "Persisted table metadata ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<TableContextRead>("Table context"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or table context not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Put<TableContextUpdateRequest>("/v1/database/{id}/table-context/{tableId}", _DatabaseHandler.UpdateTableContextAsync,
                api => api.WithTag("Context").WithSummary("Update table context")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithParameter(OpenApiParameterMetadata.Path("tableId", "Persisted table metadata ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<TableContextUpdateRequest>("Table context update", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<TableContextRead>("Updated table context"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or table not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<BuildTableContextRequest>("/v1/database/{id}/table-context/build", KeepAlive(_ChatHandler.BuildAllTableContextsAsync),
                api => api.WithTag("Context").WithSummary("Build table context for all or selected tables using a model provider")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<BuildTableContextRequest>("Table context build request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<BuildTableContextResponse>("Generated and persisted table contexts"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or provider not found"))
                    .WithResponse(409, OpenApiResponseMetadata.Error("Crawl metadata required"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<BuildTableContextRequest>("/v1/database/{id}/table-context/{tableId}/build", KeepAlive(_ChatHandler.BuildTableContextAsync),
                api => api.WithTag("Context").WithSummary("Build table context for one table using a model provider")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithParameter(OpenApiParameterMetadata.Path("tableId", "Persisted table metadata ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<BuildTableContextRequest>("Table context build request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<BuildTableContextResponse>("Generated and persisted table context"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database, provider, or table not found"))
                    .WithResponse(409, OpenApiResponseMetadata.Error("Crawl metadata required"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<DatabaseEntry>("/v1/database", _DatabaseHandler.AddDatabaseAsync,
                api => api.WithTag("Database").WithSummary("Add a new database entry")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<DatabaseEntry>("Database entry to add", true))
                    .WithResponse(201, OpenApiResponseMetadata.Json<DatabaseSummary>("Created database entry summary"))
                    .WithResponse(409, OpenApiResponseMetadata.Error("Conflict with existing database"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Put<DatabaseEntry>("/v1/database/{id}", _DatabaseHandler.UpdateDatabaseAsync,
                api => api.WithTag("Database").WithSummary("Update an existing database entry")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<DatabaseEntry>("Updated database entry", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseSummary>("Updated database entry summary"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<ContextUpdateRequest>("/v1/database/{id}/context", _DatabaseHandler.UpdateDatabaseContextAsync,
                api => api.WithTag("Context").WithSummary("Update database context")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<ContextUpdateRequest>("Context update request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseContextUpdateResponse>("Updated context"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<DatabaseConnectivityTestRequest>("/v1/database/test", _DatabaseHandler.TestDatabaseRequestAsync,
                api => api.WithTag("Database").WithSummary("Test unsaved database settings")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<DatabaseConnectivityTestRequest>("Database settings to test", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseConnectivityTestResponse>("Connectivity result"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post("/v1/database/{id}/test", _DatabaseHandler.TestSavedDatabaseAsync,
                api => api.WithTag("Database").WithSummary("Test saved database settings")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseConnectivityTestResponse>("Connectivity result"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<BuildContextRequest>("/v1/database/{id}/context/build", KeepAlive(_ChatHandler.BuildContextAsync),
                api => api.WithTag("Context").WithSummary("Build database context using a model provider")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<BuildContextRequest>("Context build request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<BuildContextResponse>("Generated and persisted context"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<BuildContextRequest>("/v1/database/{id}/context/build/stream", _ChatHandler.BuildContextStreamAsync,
                api => api.WithTag("Context").WithSummary("Generate database context and stream its progress")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<BuildContextRequest>("Context build request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Text("Server-sent event stream with context build progress"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Delete("/v1/database/{id}", _DatabaseHandler.DeleteDatabaseAsync,
                api => api.WithTag("Database").WithSummary("Delete a database entry")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithResponse(204, OpenApiResponseMetadata.NoContent("Deleted"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post("/v1/database/{id}/crawl", _DatabaseHandler.CrawlDatabaseAsync,
                api => api.WithTag("Metadata").WithSummary("Re-crawl database schema")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Json<DatabaseDetail>("Crawl result"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post("/v1/database/{id}/crawl/stream", _DatabaseHandler.CrawlDatabaseStreamAsync,
                api => api.WithTag("Metadata").WithSummary("Re-crawl database schema with streamed progress")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithResponse(200, OpenApiResponseMetadata.Text("Server-sent event stream with crawl status events"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<QueryRequest>("/v1/database/{id}/query", _DatabaseHandler.ExecuteQueryAsync,
                api => api.WithTag("Database").WithSummary("Execute a SQL query, or several statements in one transaction when the database allows it")
                    .WithParameter(OpenApiParameterMetadata.Path("id", "Database entry ID"))
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<QueryRequest>("SQL query to execute", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<QueryResult>("Query result"))
                    .WithResponse(403, OpenApiResponseMetadata.Error("Query type not permitted"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/chat/options", _ChatHandler.GetOptionsAsync,
                api => api.WithTag("Chat").WithSummary("Get chat options")
                    .WithResponse(200, OpenApiResponseMetadata.Json<ChatOptionsResponse>("Chat database and provider options"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<ChatRequest>("/v1/chat/prompt", _ChatHandler.PromptPreviewAsync,
                api => api.WithTag("Chat").WithSummary("Preview the prepared chat prompt")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<ChatRequest>("Chat prompt preview request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<ChatPromptPreviewResponse>("Prepared chat prompt"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<ChatRequest>("/v1/chat", KeepAlive(_ChatHandler.ChatAsync),
                api => api.WithTag("Chat").WithSummary("Send a non-streaming chat message")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<ChatRequest>("Chat request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<ChatResponseResult>("Chat response"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Post<ChatRequest>("/v1/chat/stream", _ChatHandler.ChatStreamAsync,
                api => api.WithTag("Chat").WithSummary("Send a streaming chat message")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<ChatRequest>("Chat request", true))
                    .WithResponse(200, OpenApiResponseMetadata.Text("Server-sent event stream with chat tokens and telemetry"))
                    .WithResponse(404, OpenApiResponseMetadata.NotFound("Database or provider not found"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Get("/v1/settings", _SettingsHandler.GetSettingsAsync,
                api => api.WithTag("Settings").WithSummary("Read redacted server settings")
                    .WithResponse(200, OpenApiResponseMetadata.Json<SettingsReadResponse>("Redacted server settings"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);

            rest.Put<SettingsUpdateRequest>("/v1/settings", _SettingsHandler.UpdateSettingsAsync,
                api => api.WithTag("Settings").WithSummary("Update server settings")
                    .WithRequestBody(OpenApiRequestBodyMetadata.Json<SettingsUpdateRequest>("Settings update", true))
                    .WithResponse(200, OpenApiResponseMetadata.Json<SettingsReadResponse>("Updated redacted server settings"))
                    .WithSecurity("Bearer", Array.Empty<string>()), true);
        }

        private static void RegisterOpenApiComponents()
        {
            Type[] componentRoots =
            {
                typeof(ApiErrorResponse),
                typeof(HealthStatusResponse),
                typeof(SetupStateRead),
                typeof(SetupStateUpdateRequest),
                typeof(EnumerationResult<ModelProviderSummary>),
                typeof(ModelProviderRead),
                typeof(ModelProviderUpdate),
                typeof(ModelProviderSummary),
                typeof(List<EndpointHealthStatus>),
                typeof(EndpointHealthStatus),
                typeof(ProviderConnectivityTestRequest),
                typeof(ProviderConnectivityTestResponse),
                typeof(EnumerationResult<DatabaseSummary>),
                typeof(DatabaseSummary),
                typeof(DatabaseReadDetail),
                typeof(DatabaseEntry),
                typeof(DatabaseTableListResult),
                typeof(DatabaseRelationshipListResult),
                typeof(DatabaseIntelligenceResponse),
                typeof(AgentPackResponse),
                typeof(List<TableContextRead>),
                typeof(TableContextRead),
                typeof(TableContextUpdateRequest),
                typeof(BuildTableContextRequest),
                typeof(BuildTableContextResponse),
                typeof(DatabaseContextUpdateResponse),
                typeof(DatabaseConnectivityTestRequest),
                typeof(DatabaseConnectivityTestResponse),
                typeof(BuildContextRequest),
                typeof(BuildContextResponse),
                typeof(DatabaseDetail),
                typeof(QueryRequest),
                typeof(QueryResult),
                typeof(ChatOptionsResponse),
                typeof(ChatRequest),
                typeof(ChatPromptPreviewResponse),
                typeof(ChatResponseResult),
                typeof(SettingsReadResponse),
                typeof(SettingsUpdateRequest)
            };

            foreach (Type type in componentRoots)
            {
                OpenApiSchemaFactory.Create(type);
            }
        }

        private async Task DefaultRestRouteAsync(HttpContextBase ctx)
        {
            ctx.Response.StatusCode = 404;
            ctx.Response.ContentType = Constants.JsonContentType;
            await ctx.Response.Send(Serializer.SerializeJson(new ApiErrorResponse(ApiErrorEnum.NotFound, "Route not found."), true)).ConfigureAwait(false);
        }

        private Func<ApiRequest, Task<object>> KeepAlive(Func<ApiRequest, Task<object>> handler)
        {
            return LongRunningRequest.Wrap(handler, () => _SettingsManager.Settings.Rest.KeepAliveIntervalMs, DescribeRestException);
        }

        private async Task SendRestExceptionAsync(HttpContextBase ctx, Exception ex)
        {
            (int statusCode, object body) = DescribeRestException(ex);
            ctx.Response.StatusCode = statusCode;
            ctx.Response.ContentType = Constants.JsonContentType;
            await ctx.Response.Send(Serializer.SerializeJson(body, true)).ConfigureAwait(false);
        }

        private (int StatusCode, object Body) DescribeRestException(Exception ex)
        {
            _Logging.Warn(_Header + "exception: " + ex.Message);

            // The middleware handles the exception, so Watson never sees it: attach it to Watson's request span
            // (Activity.Current for the handler) and count it by type.
            TablixMetrics.RecordError(TelemetryNames.ComponentRest, ex);
            try { Activity.Current?.AddException(ex); } catch (Exception) { }

            int statusCode = 500;
            ApiErrorEnum errorType = ApiErrorEnum.InternalError;

            if (ex is KeyNotFoundException)
            {
                statusCode = 404;
                errorType = ApiErrorEnum.NotFound;
            }
            else if (ex is ArgumentException || ex is ArgumentNullException)
            {
                statusCode = 400;
                errorType = ApiErrorEnum.BadRequest;
            }
            else if (ex is UnauthorizedAccessException)
            {
                statusCode = 401;
                errorType = ApiErrorEnum.AuthenticationFailed;
            }
            else if (ex is InvalidOperationException)
            {
                statusCode = 409;
                errorType = ApiErrorEnum.Conflict;
            }

            return (statusCode, new ApiErrorResponse(errorType, ex.Message));
        }

        private async Task AwaitBackgroundTaskAsync(Task task, string component)
        {
            if (task == null) return;

            Task completedTask = task.IsCompleted
                ? task
                : await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

            if (completedTask != task)
            {
                _Logging?.Warn(_Header + component + " did not stop within 5 seconds");
                return;
            }

            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + component + " stopped with error: " + ex.Message);
            }
        }

        private void InitializeMcp()
        {
            TablixSettings settings = _SettingsManager.Settings;

            _McpServer = new McpHttpServer(settings.Rest.Hostname, settings.Rest.McpPort);
            _McpServer.ServerName = Constants.ProductName;
            _McpServer.ServerVersion = Constants.ProductVersion;

            // MCP is trusted (no authentication), so this handler always admits the request. Its only job is to carry
            // the inbound W3C trace context into the tool handler, because Voltaic exposes the HTTP request to the
            // authentication hook but not to tool handlers.
            _McpServer.AuthenticationHandler = McpTelemetry.CaptureTraceContextAsync;

            McpToolRegistrar.RegisterAll(
                (name, description, inputSchema, handler) =>
                {
                    _McpServer.RegisterTool(
                        name,
                        description,
                        inputSchema,
                        async (args, callContext, token) => await McpTelemetry.InvokeToolAsync(
                            name,
                            callContext,
                            () => handler(ToToolArguments(args)),
                            token).ConfigureAwait(false));
                },
                _Persistence,
                _CrawlCache,
                (msg) => _Logging.Debug(_Header + msg));
        }

        /// <summary>
        /// Convert Voltaic RPC parameters into a JSON value the tool registrar can deserialize.
        /// RpcParameters itself must not be serialized directly; its raw JSON carries the arguments.
        /// </summary>
        private static object ToToolArguments(RpcParameters args)
        {
            if (args == null || !args.HasValue || String.IsNullOrWhiteSpace(args.RawJson)) return null;

            using (JsonDocument document = JsonDocument.Parse(args.RawJson))
            {
                return document.RootElement.Clone();
            }
        }

        #endregion
    }
}
