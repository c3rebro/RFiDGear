namespace RFiDGear.Contracts
{
    /// <summary>
    /// How a task that an extension contributes ended. The names are a subset of the normalized error codes of RFiDGear (the
    /// result of every task, which a later task can be made to depend on), so a project that says "run this task when task 3 ended
    /// <c>ProtocolConstraint</c>" means the same for a task of an extension as for a built-in one; a test of the application pins that
    /// every name is a code of the application. The numbers are fixed, so a name is never renumbered.
    /// </summary>
    public enum ExtensionTaskStatus
    {
        /// <summary>The task did what it is for.</summary>
        NoError = 0,

        /// <summary>The task ran and its answer is "no": a comparison or a check that did not hold. This is an answer, not a fault.</summary>
        IsNotTrue = 1,

        /// <summary>The task cannot be done as asked: the settings are invalid, the card cannot hold the data, or the tag is of a kind that the task does not support. Nothing was written, or what was written is said in the detail.</summary>
        ProtocolConstraint = 2,

        /// <summary>The reader or the card did not answer, or the card was taken away.</summary>
        TransportError = 3,

        /// <summary>The card refused a key or a password.</summary>
        AuthFailure = 4,

        /// <summary>The card or the application did not allow the operation.</summary>
        PermissionDenied = 5,

        /// <summary>The result is not known: the task threw, ran out of time, or its outcome cannot be told.</summary>
        Unknown = 6
    }
}
