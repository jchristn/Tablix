namespace Tablix.Core.Models
{
    /// <summary>
    /// Server-sent event payload for database context build progress.
    /// </summary>
    public class ContextBuildProgressEvent
    {
        #region Public-Members

        /// <summary>
        /// Event type: started, progress, completed, or failed.
        /// </summary>
        public string EventType { get; set; } = "progress";

        /// <summary>
        /// Stage: prepared (the schema prompt is ready), reading (the model has the prompt and has not answered),
        /// thinking (the model is reasoning), writing (context text is arriving), saving, completed, or failed.
        /// </summary>
        public string Stage { get; set; } = null;

        /// <summary>
        /// Database entry identifier.
        /// </summary>
        public string DatabaseId { get; set; } = null;

        /// <summary>
        /// Human-readable progress message.
        /// </summary>
        public string Message { get; set; } = null;

        /// <summary>
        /// Number of tables described to the model. Set on the started event.
        /// </summary>
        public int? TablesIncluded { get; set; } = null;

        /// <summary>
        /// Number of tables in the crawled schema. Set on the started event.
        /// </summary>
        public int? TableCount { get; set; } = null;

        /// <summary>
        /// Estimated size of the prompt in tokens. Set on the started event.
        /// </summary>
        public int? PromptTokens { get; set; } = null;

        /// <summary>
        /// Characters of reasoning received so far, when the model reasons before it answers.
        /// </summary>
        public int? ThinkingCharacters { get; set; } = null;

        /// <summary>
        /// Characters of context received so far.
        /// </summary>
        public int? OutputCharacters { get; set; } = null;

        /// <summary>
        /// Context text received since the previous event.
        /// </summary>
        public string Delta { get; set; } = null;

        /// <summary>
        /// Whether this event is terminal.
        /// </summary>
        public bool Terminal { get; set; } = false;

        /// <summary>
        /// Server-side elapsed time in milliseconds.
        /// </summary>
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// Error message for a failed build.
        /// </summary>
        public string Error { get; set; } = null;

        /// <summary>
        /// Saved context and telemetry. Set on the completed event.
        /// </summary>
        public BuildContextResponse Result { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ContextBuildProgressEvent()
        {
        }

        #endregion
    }
}
