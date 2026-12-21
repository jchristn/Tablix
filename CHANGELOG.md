# Changelog

## Unreleased

### Added

- Added multi-statement queries for the REST query endpoint and dashboard Query page, off by default and enabled per database with `AllowMultiStatement`. Every statement is validated before any runs, and the batch runs in one transaction that is rolled back on the first failure. An outer `START TRANSACTION`/`BEGIN` and `COMMIT` pair is accepted. MCP and chat always run one statement at a time.
- Added `RowsAffected`, `Statements`, and `RolledBack` to `QueryResult`. The Query page shows rows affected and the outcome of each statement.
- Added the `batch` value to the `statement` telemetry label.
- Added `POST /v1/model/{id}/load`, which loads an Ollama model into memory without generating anything. The Chat page calls it when a model is selected and shows whether the model is loading, loaded, or failed to load.
- Added `Rest.KeepAliveIntervalMs` (default 15000) and keep-alives for slow responses. Slow model endpoints can opt in with `Accept: text/event-stream`; clients that do not opt in see no change.
- Added sorting by column header and a refresh icon to every dashboard table, and a button on the sign-in page that reveals the API key.
- Added `POST /v1/database/{id}/context/build/stream`, which reports each step of a context build and the text as the model writes it. A stream that ends early is reported as a failure and never replaces saved context.
- Added progress and a **Run in Background** button to the Build Context dialog, with the time of each step, the size of the prompt, and the text as it is written. A notice follows the build on every page and says when it finishes.
- Added a progress dialog for **Build Contexts** and **Build Context** on the Tables page, with the state and time of each table, an estimate of the time left, and a **Run in Background** button. Runs continue while you use other dashboard pages.
- Added a warning before a build replaces existing context, in the Build Context dialog, on the Tables page, for single tables on the database page, and in the setup wizard.
- Added a dialect-aware SQL tokenizer and statement classifier, ported from Hugo, with its classifier test table.

### Security

- `AllowedQueries` is now checked against every operation a statement performs, not only its first keyword. An entry that allowed only `SELECT` previously accepted a CTE that deletes, a second T-SQL statement without a semicolon, `SELECT ... INTO`, `SELECT ... FOR UPDATE`, and functions such as `nextval` and `pg_terminate_backend`.

- Pinned `System.Security.Cryptography.Pkcs` to 10.0.13, replacing a vulnerable version that `Microsoft.Data.SqlClient` brings in (GHSA-846f-f764-76mx).
- The SQLite crawler passes table and index names as parameters instead of building SQL from them.

### Changed

- The crawl at server startup now updates the saved schema. A failed startup crawl keeps the last good one.
- `ColumnDetail.MaxLength` is now a 64-bit integer.
- `POST /v1/database/{id}/context/build` now finishes and saves the context even if the client disconnects while the model is working.
- Provider tests, connection tests, crawl progress, and table context builds now report in a dialog instead of a card or text elsewhere on the page.
- Clicking a table on the Tables page opens a dialog that fills 95% of the window and lists the table's columns, relationships, and indexes.
- Rebuilt the Database Intelligence card so long table and column names wrap inside it.
- Redesigned the dashboard: a sidebar with grouped navigation and an active-page marker (a slide-out menu on narrow screens), a slim top bar, new light and dark palettes, and restyled tables, forms, badges, dialogs, chat, and sign-in. Save and Cancel stay visible while long dialogs scroll.
- Semicolons inside strings, comments, and quoted names no longer cause a query to be rejected, and repeated trailing semicolons are ignored.
- Queries that worked before can now need more permissions: `CREATE` for `SELECT ... INTO`, `UPDATE` for locking reads, `CALL` for side-effecting functions, `EXEC` for dangerous ones, and `DELETE` for a `MERGE` that deletes.
- MySQL executable comments (`/*! ... */`), NUL characters, and unterminated strings or comments are rejected.
- `QueryValidator.Validate` now takes the database type, and `IDatabaseCrawler` gains `ExecuteBatchAsync`.
- The state store gains schema migration 4, applied automatically at startup.

### Fixed

- The MySQL crawler no longer marks a column as a primary key because another table's primary key has a column with the same name. Crawl again to correct saved metadata, and rebuild context that was generated from it.
- The MySQL crawler no longer reports a negative maximum length for `LONGTEXT`, `LONGBLOB`, and `JSON` columns.
- Crawls no longer fail on MySQL and SQLite indexes over expressions, or on SQLite foreign keys that name no parent column.
- Columns are listed in their table order for MySQL, PostgreSQL, and SQL Server.
- Database intelligence no longer treats names such as `catalog`, `statement`, and `is_paid` as logs, statuses, and keys.
- The `tablix_list_relationships` tool description now says that `includeInferred` returns inferred joins.
- Checkboxes in the database form are no longer pressed against their labels.
- Chat, context generation, and provider tests no longer lose their connection behind a load balancer when a model is silent for longer than its idle timeout (60 seconds by default on an AWS Application Load Balancer). Health checks passed while this happened, because they finish quickly.
- A chat stream that fails after it has started now ends with an `error` event, the failure is logged, and the dashboard says when a stream ends early.
- The Crawl Status dialog keeps one size while a crawl runs, and its progress bar keeps up with fast crawls.
- A failed action on the database page no longer replaces the whole page with the error text, and refreshing keeps table context that has not been saved.

## v0.3.1 - ALPHA (2026-10-03)

### Added

- Added production observability: metrics, traces, and logs for every major code path, exported through one Radiant 0.1.2 telemetry host and documented in [TELEMETRY.md](TELEMETRY.md).
  - The `Tablix` meter and activity source cover the crawl pipeline (jobs, per-stage duration including queued, last success, tables), crawl cache, chat (outcomes, execution paths, per-stage latency, tool calls, time to first token), context generation (queued, inference, persist), context writes, SQL queries by source and statement (including rejections), operations against user-configured databases, model provider calls and tokens, provider health state and transitions, MCP tool calls, the Tablix state store (operations, lock wait), handled errors by type, build info, and configuration flags.
  - Watson's built-in HTTP telemetry is explicitly enabled and exported alongside .NET runtime and HTTP client metrics. Watson's request-duration histogram gets seconds-scale buckets.
  - Spans for every chat stage, crawl stage, context-build stage, model call, database operation, persistence operation, and MCP tool call. W3C `traceparent` is honored on REST and MCP and propagated to model providers; background work runs as linked root traces.
  - Tablix log messages are exported with trace and span ids for Loki.
  - New `Telemetry` section in `tablix.json` (OTLP endpoint and protocol, in-process Prometheus endpoint, optional direct Loki export, sampling, export interval), defaulting to `127.0.0.1`.
- Added the observability stack to `docker/compose.yaml`: OpenTelemetry Collector, Prometheus, Tempo, Loki, and Grafana, pinned, healthchecked, and started in dependency order, with eight provisioned Grafana dashboards in a **Tablix** folder (`assets/grafana/`).
- Added an **External Services** card to the dashboard home page with the URL, default credentials, copy control, and reachability of each bundled observability service.
- Added `build-all.sh`, `build-server.sh`, and `build-dashboard.sh`, equivalent to the existing `.bat` scripts.
- Added telemetry tests (in-memory listeners, an end-to-end Prometheus scrape, and dashboard and stack contract checks) to the shared Touchstone suites.

### Fixed

- Fixed MCP tool arguments not reaching Tablix tool handlers after the Voltaic 1.1.0 upgrade, which made every tool that takes a `databaseId` report it as missing.
- MCP clients are now pointed at the Streamable HTTP endpoint `http://localhost:9102/mcp`. The JSON-RPC `/rpc` endpoint in Voltaic 1.1.0 does not return the stateless-revision results Claude Code requires, so Claude Code could connect but list no tools.
- Fixed MCP table lookups returning null `TableId` values and failing to resolve table names. Crawls held only in the crawl cache, such as the startup crawl, now carry the same table IDs as persisted metadata.
- Fixed `--install-mcp` writing Codex configuration to `~/.codex/config.json`, which Codex does not read. It now writes a `[mcp_servers.tablix]` table to `~/.codex/config.toml`.
- Fixed `--install-mcp` rewriting JSON client configs with PascalCase keys and dropping unknown MCP server fields such as `headers`. Only the `tablix` entry is changed now.

### Changed

- Updated NuGet dependencies, including Voltaic 2.0.0, Watson 7.2.0, PolyPrompt 2.6.0, and SyslogLogging 2.2.2.
- Updated NuGet dependencies: PolyPrompt 2.6.0 -> 3.1.0, Voltaic 2.0.0 -> 2.2.1, Watson 7.2.0 -> 7.2.2, SyslogLogging 2.2.2 -> 2.3.1, Microsoft.Data.SqlClient 7.1.0 -> 7.1.1, Touchstone 0.1.12 -> 0.2.0, NUnit 4.6.1 -> 5.0.0, and coverlet.collector 10.0.1 -> 10.1.0.
- Migrated model provider calls to PolyPrompt 3: `OpenAiCompletionClient`, `GeminiCompletionClient`, and `OllamaCompletionClient` replace the 2.x all-in-one clients; provider temperature, top-p, and max tokens are set on the client `Defaults`; `CompletionOptions` replaces `ChatCompletionOptions`; `TokenUsage` replaces `ChatStreamingUsage`; and native tool-chat requests carry model and sampling settings in `ToolChatRequest.Options`. A blank provider model is no longer assigned to the client, because PolyPrompt 3 rejects a blank `Model`.
- With Voltaic 2.2.1, a handshake-era MCP request other than `initialize` that has no `MCP-Session-Id` (including `ping`) gets HTTP 400 and `-32600`. Stateless `2026-07-28` clients such as Claude Code are unaffected. Live-server MCP tests now open a session with `initialize`, and new tests cover the sessionless rejection and session issuance.
- Added tests for the PolyPrompt 3 migration: the completion client chosen per provider type, client defaults from provider settings, per-call `CompletionOptions`, and tool-chat settings on `ToolChatRequest.Options`.
- Product, assembly, and REST health version is now 0.3.1. Docker images remain tagged `v0.3.0` and `latest`.
- With Voltaic 2.0.0 the MCP server lists only the Tablix tools. Voltaic's demo tools (`ping`, `echo`, `getTime`, `getSessions`) are no longer published; `getSessions` had disclosed every client's session ID.
- MCP `ping` now returns an empty result (`{}`) instead of `"pong"`, as the MCP specification requires.
- Tablix tools are reachable only through `tools/call`. Calling a tool name as a bare JSON-RPC method returns `-32601` (method not found).
- Stopped tracking `.claude/settings.local.json`, which holds machine-local settings.
- Docker healthchecks probe `127.0.0.1` instead of `localhost`.
- `CrawlerFactory.Create` now returns the crawler wrapped in `InstrumentedDatabaseCrawler`; the concrete crawler is available through its `Inner` property.

## v0.3.0 - ALPHA (2026-07-22)

### Added

- Added verified-answer metadata to REST chat responses and streaming completion events, including verification state, SQL, row counts, and evidence when Tablix executed a query.
- Added deterministic schema-to-domain intelligence through REST `GET /v1/database/{id}/intelligence` and dashboard Database Detail: domain entities, metrics, filters, freshness columns, ambiguity signals, context quality, and agent pack.
- Added REST `GET /v1/database/{id}/agent-pack` for MCP-ready database instructions and starter questions.
- Added name-based inferred relationship candidates behind `includeInferred` for REST and MCP relationship listing.
- Added MCP `tablix_get_database_intelligence` and `tablix_get_agent_pack`.
- Added chat ambiguity detection for terms such as active, latest, revenue, status, owner, and customer; Tablix asks a clarification question instead of executing speculative SQL.
- Added REST chat native tool exposure for `tablix_update_database_context` and `tablix_update_table_context` when `Chat.Tools.AllowContextUpdates` is enabled.
- Added typed chat context update arguments and result models for provider tool calls.
- Added dashboard contract tests covering chat context tool exposure, exact routing, typed payloads, persistence hooks, and no dynamic JSON DOM usage.

### Changed

- Updated dashboard chat prompt guidance so models persist durable database/table insights through context update tools without storing secrets, raw rows, or unsupported guesses.
- Consolidated REST hosting on Watson 7 built-in API routing/OpenAPI support and removed the deprecated SwiftStack server dependency.
- Updated release docs, Docker Compose image tags, product constants, and package versions for v0.3.0.

## v0.2.0 - ALPHA (2026-07-11)

SQLite-backed product state, large-schema discovery, persisted context, dashboard chat, setup wizard, and test infrastructure release.

This release changes Tablix from a primarily full-schema discovery surface into a database-agent workspace: persist product state in `tablix.db`, guide users through first-run setup, page through compact schema indexes before inspecting table geometry, generate durable database/table context, and chat with a selected database through configured model providers.

### Added

- Added paginated table listing for large schemas through REST `GET /v1/database/{id}/tables` and MCP `tablix_list_tables`
- Added compact declared relationship listing through REST `GET /v1/database/{id}/relationships` and MCP `tablix_list_relationships`
- Added `NextSkip` continuation metadata to paginated responses
- Added optional `maxTables` and `skip` parameters to MCP `tablix_discover_database`
- Added focused context updates through REST `POST /v1/database/{id}/context`
- Added streamed schema crawl progress through REST `POST /v1/database/{id}/crawl/stream` and dashboard crawl status rendering, now including table-level and relationship-analysis progress events
- Added dashboard context viewing and inline editing on database detail pages, backed by the focused context update API
- Added copyable, fixed-size database context display on database detail pages
- Added dashboard Build Context flow and REST `POST /v1/database/{id}/context/build` to generate and persist database context from the last successful crawl through a configured model provider
- Added REST `POST /v1/database/{id}/table-context/build` and `POST /v1/database/{id}/table-context/{tableId}/build` plus dashboard and setup wizard flows for model-generated table context
- Added MCP context management tools for single and batch database/table context reads and writes: `tablix_get_database_context`, `tablix_get_table_context`, `tablix_update_database_context`, and `tablix_update_table_context`
- Added SQLite persistence in `tablix.db` for model providers, configured databases, crawl metadata, database context, table context, and setup wizard state
- Added `Persistence.Type` and `Persistence.Filename` bootstrap settings in `tablix.json`
- Added REST setup APIs: `GET /v1/setup`, `PUT /v1/setup`, `POST /v1/setup/complete`, and `POST /v1/setup/dismiss`
- Added REST model provider APIs under `/v1/model`, including saved and unsaved provider connectivity tests
- Added model provider `MaxConcurrentRequests` to bound parallel provider calls during batch operations
- Added REST database connectivity test APIs and table-context APIs under `/v1/database`
- Added dashboard Models page for provider CRUD and validation
- Added first-run setup wizard for provider validation, database validation, crawl, database context, and table context
- Added dense setup wizard table-context review grid that updates each table context editor as individual provider requests complete
- Added table-level context editing on database detail pages
- Added Docker seed `tablix.db` files for runtime and factory reset
- Added Databases row action overflow menu with Build Context and Delete actions
- Added Query result JSON copy and CSV download controls
- Added PolyPrompt-backed REST chat APIs: `GET /v1/chat/options`, `POST /v1/chat`, and `POST /v1/chat/stream`
- Upgraded PolyPrompt usage to `2.0.0` and added native streaming tool-chat orchestration for providers/models configured to support tools
- Added prompt-processing settings for native tool preference, data-request execution, SQL-only intent preservation, server fallback planning, schema-refresh retry, and planning/tool iteration limits
- Added dashboard Chat page with database/provider selectors, streaming and non-streaming responses, markdown rendering, inline query tool calls, and telemetry hover details
- Added server-side Chat fallback execution loop so permitted data requests can still execute when a model/provider does not emit a native tool call
- Added redacted settings APIs: `GET /v1/settings` and `PUT /v1/settings`
- Added dashboard Settings page with structured forms for REST/MCP, API keys, logging, persistence, chat defaults, prompt processing, and chat tools
- Extended MCP `tablix_update_context` with `replace` and `append` modes plus a `scope` discriminator for database or table context
- Expanded MCP tool descriptions with model-facing guidance for pagination, large schemas, relationship fidelity, query safety, and context persistence
- Clarified MCP query guidance so data-answer or action requests such as counts, totals, lists, "show me", add, update, and delete should execute permitted queries instead of only returning SQL text
- Added persisted model provider templates for Ollama, OpenAI, OpenAI-compatible endpoints, and Gemini
- Added provider-specific system prompt overrides to the dashboard Models workflow, allowing one model endpoint to replace the global chat prompt when explicitly configured
- Added selected-language-aware dashboard localization infrastructure and a compact language selector for English, Spanish, French, Italian, Portuguese, Mandarin, Cantonese, Kanji-labeled Japanese, Japanese, and Farsi visible text, control help, placeholders, aria labels, and tooltips
- Added `build-all.bat` as the aggregate release build entry point for publishing both dashboard and server Docker images with the same version tag

### Changed

- Updated `Tablix.Core` and `Tablix.Server` package versions to `0.2.0`
- Updated README, GETTING_STARTED, REST API documentation, Docker tags, and Postman collection for v0.2.0
- Added `MCP_API.md` as a complete reference for MCP tools, schemas, examples, and agent guidance
- Added `GETTING_STARTED.md` with a step-by-step Docker-to-chat onboarding flow
- Updated the default chat system prompt to restrict model conversation to the selected database, its structure, contents, and relationships
- Updated dashboard runtime configuration so Docker uses `TABLIX_SERVER_URL` for the nginx proxy while the login page displays the configured server URL; local Vite can use `VITE_TABLIX_SERVER_URL` or `TABLIX_SERVER_URL`
- Changed server startup so REST and MCP listeners start before initial background database crawls complete
- Added Docker Compose healthchecks for server and UI containers with a 5 second interval and 2 second timeout, made the UI depend on a healthy backend, and added a configurable 15 second UI startup delay
- Changed Docker persistence mounting to use `/data/tablix.db` backed by the host `docker/` directory, allowing the server to create and initialize the SQLite product-state database when the file is missing
- Updated chat and MCP guidance to refresh schema after bad/unknown column or column type errors and correct saved context when refreshed schema proves it stale
- Updated chat prompt guidance to tell models to execute allowed Tablix query-tool calls when the user asks for data that can be answered from the selected database
- Changed model provider defaults so `UseNativeToolCalls` is enabled automatically when `SupportsNativeToolCalls` is enabled
- Changed dashboard table views to use wider layouts and shared viewport-positioned overflow action menus
- Changed the dashboard language selector width so longer native language labels are visible in the topbar
- Moved configured databases and model providers out of `tablix.json` and into `tablix.db`
- Updated Docker Compose to mount `tablix.db` as the product-state database
- Added direct `SQLitePCLRaw.lib.e_sqlite3` package override to resolve the transitive vulnerability warning from 2.1.11

### Fixed

- Fixed `SyslogServer(string hostname, int port)` to validate constructor port range consistently with the `Port` property setter
- Fixed database discovery/read responses so MCP and REST no longer return configured database usernames or plaintext passwords
- Fixed Docker default and factory settings so `tablix.json` is a bootstrap file and provider/database product state lives in `tablix.db`
- Fixed the Docker Compose dashboard server URL to use `http://tablix-server:9100`
- Fixed the Docker dashboard nginx proxy so `/v1/...` API requests preserve their full path and query string when forwarded to the Tablix server
- Fixed Chat page layout so transcript scrolling is constrained to the chat window while the composer remains visible
- Fixed Chat page empty state so the introductory copy is centered vertically and horizontally in the transcript when no messages exist
- Fixed Chat transcript scrolling after expanding or collapsing tool-call details so users can always reach the top and bottom of the conversation
- Fixed Chat page behavior so changing the selected database or provider clears the current conversation
- Fixed Dashboard topbar sizing so route content and chat scrolling cannot shrink its vertical height
- Fixed SQLite persistence consistency by disabling connection pooling, serializing reads and writes through a single operation gate, and wrapping write batches in explicit immediate transactions with rollback
- Fixed setup wizard table-context generation so model request timeouts apply per table and model calls are bounded by provider concurrency instead of sending one long UI-proxied batch request
- Fixed dashboard container startup so its generated nginx config preserves long-running API proxy timeouts for context generation
- Fixed `/v1/chat/stream` so plain responses, fallback post-query answers, and native post-tool summaries stream PolyPrompt token chunks instead of emitting the completed assistant message as one token event
- Removed a credential-bearing local database entry from the checked-in Docker default configuration

### Testing

- Migrated tests from `Tablix.Tests` xUnit-only tests to Touchstone
- Added `Test.Shared` as the central source of truth for test descriptors
- Added `Test.Automated`, `Test.Xunit`, and `Test.Nunit` runners
- Preserved existing settings, serialization, query validation, pagination, and SQLite crawler coverage
- Added schema projection coverage for paginated table lists and relationship edges
- Added MCP guidance coverage to prevent regressions in model-facing tool instructions
- Added credential redaction coverage for database summaries and MCP database discovery
- Added settings coverage for chat provider defaults, prompt-processing defaults, provider tool capability fields, and provider enum serialization
- Added model guard coverage for chat telemetry, chat request list handling, and provider API key redaction
- Added crawl progress event payload coverage
- Expanded shared Touchstone coverage from 53 to 167 descriptors across query validation, settings persistence, serialization, SQLite edge cases, schema projection, model guards, crawler factory, crawl cache, MCP tool behavior, credential redaction, Docker dashboard proxy packaging, prompt-processing contracts, setup wizard behavior, localized dashboard tooltips, streaming chat contracts, provider prompt overrides, action menu consistency, and dashboard/server API contract checks

### Code Quality

- Enforced explicit local declarations by avoiding `var`
- Removed tuple usage in favor of named types
- Removed direct JSON DOM use such as `JsonElement`, `JsonNode`, `JsonObject`, and `JsonArray` from Tablix code and tests
- Split C# source so each file contains no more than one class, enum, interface, delegate, or struct declaration
- Enabled XML documentation file generation for Core, Server, and shared test projects

### Upgrade Notes

- Prefer `tablix_list_tables`, `tablix_list_relationships`, and `tablix_discover_table` for agent workflows against unknown or large schemas. Keep `tablix_discover_database` for small databases or explicit full-schema requests.
- Paginated list responses expose continuation through `NextSkip`. Continue paging until `EndOfResults` is true.
- `tablix_list_tables` returns compact summaries, not full table geometry. Agents should call `tablix_discover_table` before generating SQL against a table.
- `tablix_list_relationships` reports declared foreign keys by default and can include name-based inferred relationship candidates with `includeInferred`; missing declared edges do not prove that two tables are unrelated.
- `tablix_update_database_context` and `tablix_update_table_context` write back to `tablix.db`; callers should use them only for human-approved or workflow-approved context and should not store secrets or raw query results. `tablix_update_context` remains available as a generic scoped compatibility tool.
- Database discovery and REST read responses are redacted: `User` and `Password` are accepted only in write requests and are represented in read responses as `HasUser` and `HasPassword`.
- Existing pre-persistence `tablix.json` files can be imported into an empty `tablix.db`; new default JSON files no longer contain providers or configured databases.

## v0.1.1 - ALPHA (2026-05-05)

Patch release.

### Changes

- Updated `Voltaic` in `Tablix.Server` from `0.1.11` to `0.2.0`
- Rebuilt and verified the existing automated test suite against the updated dependency

## v0.1.0 - ALPHA (2026-03-20)

Initial release.

### Features

- **Database providers**: SQLite, PostgreSQL, MySQL, SQL Server - schema crawl and query execution
- **Schema discovery**: crawl tables, columns, primary keys, foreign keys, and indexes on startup or on demand
- **REST API**: seven endpoints with Bearer token authentication and OpenAPI/Swagger documentation
- **MCP tools**: six Voltaic-based tools (`tablix_discover_databases`, `tablix_discover_database`, `tablix_list_tables`, `tablix_discover_table`, `tablix_execute_query`, `tablix_update_context`) for AI agent integration
- **MCP auto-installer**: `--install-mcp` CLI flag patches config for Claude Code, Cursor, Codex, and Gemini
- **Query validation**: per-database `AllowedQueries` enforcement with semicolon rejection and comment stripping
- **Degraded state**: non-fatal crawl failures with per-database error reporting
- **Dashboard**: React/Vite UI with light/dark mode, API key login, database CRUD, schema browser, query execution
- **Docker Compose**: prebuilt image deployment with sample SQLite database and factory reset scripts
- **Test suite**: unit and integration tests covering settings, validation, crawl, and CRUD operations
