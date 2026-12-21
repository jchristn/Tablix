namespace Tablix.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Result of validating SQL text before execution.
    /// </summary>
    public class QueryValidationResult
    {
        #region Public-Members

        /// <summary>
        /// Reason the text was rejected, or null when it may be executed.
        /// </summary>
        public string Error { get; set; } = null;

        /// <summary>
        /// Whether the text may be executed.
        /// </summary>
        public bool IsValid
        {
            get { return Error == null; }
        }

        /// <summary>
        /// Whether the text contained more than one statement and must run as a batch, in one transaction.
        /// </summary>
        public bool IsMultiStatement { get; set; } = false;

        /// <summary>
        /// Statements to execute, in order and without separators. Empty when rejected. Never null.
        /// </summary>
        public List<string> Statements
        {
            get { return _Statements; }
            set { _Statements = value ?? new List<string>(); }
        }

        #endregion

        #region Private-Members

        private List<string> _Statements = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public QueryValidationResult()
        {
        }

        /// <summary>
        /// Create a rejected result.
        /// </summary>
        /// <param name="error">Reason for the rejection.</param>
        /// <returns>Validation result.</returns>
        public static QueryValidationResult Rejected(string error)
        {
            if (String.IsNullOrWhiteSpace(error)) throw new ArgumentNullException(nameof(error));
            return new QueryValidationResult { Error = error };
        }

        #endregion
    }
}
