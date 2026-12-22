#nullable enable
using System;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;

namespace RFiDGear.Services.ExtensionTasks
{
    /// <summary>Turns the answer of a task of an extension into the normalized error code of the application, so that a condition of a later task means the same for both.</summary>
    internal static class ExtensionTaskStatusMapper
    {
        /// <summary>Gets the error code with the name of a status.</summary>
        /// <param name="status">How the task ended.</param>
        /// <returns>The code of that name; <see cref="ERROR.Unknown"/> for a status that has none (a number that was not defined when this was written).</returns>
        internal static ERROR ToError(ExtensionTaskStatus status) =>
            Enum.TryParse<ERROR>(status.ToString(), out var error) && Enum.IsDefined(typeof(ERROR), error) && !int.TryParse(status.ToString(), out _)
                ? error
                : ERROR.Unknown;
    }
}
