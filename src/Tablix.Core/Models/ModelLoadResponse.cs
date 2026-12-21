namespace Tablix.Core.Models
{
    /// <summary>
    /// Result of asking a model provider to load its model into memory.
    /// </summary>
    public class ModelLoadResponse
    {
        /// <summary>
        /// Whether the model is loaded. False when the provider cannot load models on request.
        /// </summary>
        public bool Success { get; set; } = false;

        /// <summary>
        /// Whether this provider type loads models on request. Only Ollama does; for other types nothing is sent.
        /// </summary>
        public bool Supported { get; set; } = false;

        /// <summary>
        /// Provider identifier.
        /// </summary>
        public string ProviderId { get; set; } = null;

        /// <summary>
        /// Provider model name.
        /// </summary>
        public string Model { get; set; } = null;

        /// <summary>
        /// Outcome message.
        /// </summary>
        public string Message { get; set; } = null;

        /// <summary>
        /// Sanitized error message.
        /// </summary>
        public string Error { get; set; } = null;

        /// <summary>
        /// Runtime in milliseconds.
        /// </summary>
        public double TotalMs { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ModelLoadResponse()
        {
        }
    }
}
