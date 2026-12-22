using System;

namespace RFiDGear.Contracts
{
    /// <summary>
    /// What a task of an extension answers when it has run: how it ended and, when that needs saying, a short fixed token that says
    /// why (for example <c>CardFull</c> or <c>NotNdef</c>). The detail goes to the log and to the run result, so it is a token and
    /// not a message: letters, digits and <c>.</c>, <c>_</c>, <c>-</c>, <c>:</c> only, at most 64 characters (the host keeps nothing
    /// else), and never a UID, a key, a payload or the text of an exception.
    /// </summary>
    public sealed class ExtensionTaskResult
    {
        /// <summary>Creates a result.</summary>
        /// <param name="status">How the task ended.</param>
        /// <param name="detail">A short fixed token that says why, or <see langword="null"/>.</param>
        public ExtensionTaskResult(ExtensionTaskStatus status, string? detail = null)
        {
            if (!Enum.IsDefined(typeof(ExtensionTaskStatus), status))
            {
                throw new ArgumentOutOfRangeException(nameof(status));
            }

            Status = status;
            Detail = detail;
        }

        /// <summary>Gets the result of a task that did what it is for.</summary>
        public static ExtensionTaskResult Success { get; } = new ExtensionTaskResult(ExtensionTaskStatus.NoError);

        /// <summary>Gets how the task ended.</summary>
        public ExtensionTaskStatus Status { get; }

        /// <summary>Gets the short fixed token that says why, or <see langword="null"/> when there is none.</summary>
        public string? Detail { get; }

        /// <summary>Gets a value indicating whether the task did what it is for.</summary>
        public bool IsSuccess => Status == ExtensionTaskStatus.NoError;
    }
}
