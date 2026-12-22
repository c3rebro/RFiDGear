using System;
using System.ComponentModel.Composition;
using RFiDGear.Contracts;

namespace RFiDGear.ExtensionSdk
{
    /// <summary>
    /// Marks a class as a kind of task that an extension adds to the project and exports it to RFiDGear as
    /// <see cref="IExtensionTask"/>, together with the id that a project uses to name the kind and the name the user sees. The class
    /// needs a public parameterless constructor, is created once at start-up and has to be thread-safe (see
    /// <see cref="IExtensionTask"/>).
    /// <para>
    /// The id is stored in project files, so it is a promise: it must stay the same for as long as projects use it. It consists of
    /// 1 to 64 lower-case letters, digits, <c>.</c>, <c>_</c> or <c>-</c>; one that does not is ignored with a log entry. Ids are not
    /// shared: if two extensions use one id, neither kind is used. A project that holds a task of a kind that is not installed
    /// loads, keeps the settings of the task as they are and writes them back unchanged; the task does not run (it ends
    /// <c>ProtocolConstraint</c>).
    /// </para>
    /// </summary>
    [MetadataAttribute]
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class ExtensionTaskAttribute : ExportAttribute
    {
        /// <summary>Creates the attribute.</summary>
        /// <param name="id">The kind id stored in projects, for example <c>nfc.read-ndef</c>.</param>
        /// <param name="displayName">The name shown to the user.</param>
        public ExtensionTaskAttribute(string id, string displayName)
            : base(typeof(IExtensionTask))
        {
            Id = id;
            DisplayName = displayName;
        }

        /// <summary>Gets the kind id stored in projects.</summary>
        public string Id { get; }

        /// <summary>Gets the name shown to the user.</summary>
        public string DisplayName { get; }
    }
}
