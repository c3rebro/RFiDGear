#nullable enable
using CommunityToolkit.Mvvm.ComponentModel;

using RFiDGear.Infrastructure.AccessControl;

using System.Diagnostics.CodeAnalysis;
using System.Xml.Serialization;

namespace RFiDGear.ViewModel.TaskSetupViewModels
{
    /// <summary>
    /// The ISO names of the task "Create Application" and "Create File": the ISO ID of the DF and the DF name of a new application, the
    /// ISO file ID of a new file, as an NFC Forum Type 4 tag has them (<c>E110</c> and <c>D2760000850101</c> for the application,
    /// <c>E103</c> and <c>E104</c> for its two files). They are typed as hexadecimal digits and saved as typed, <em>only when something
    /// was typed</em>: a box that is empty (or only has spaces) is saved as no element at all, so a project that never used them has
    /// the same text, and the same revision, as before they existed.
    /// </summary>
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is MifareDesfireSetupViewModel.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class MifareDesfireSetupViewModel
    {
        private string? isoAppFileId;
        private string? isoAppDfName;
        private string? isoNewFileId;

        /// <summary>Gets or sets the ISO ID of the DF of the application to create, 4 hexadecimal digits (<c>E110</c>); <see langword="null"/> when none was typed.</summary>
        public string? IsoAppFileId
        {
            get => isoAppFileId;
            set
            {
                isoAppFileId = Normalized(value);
                IsValidIsoAppFileId = isoAppFileId == null ? null : IsUsableFileId(isoAppFileId);
                OnPropertyChanged(nameof(IsoAppFileId));
            }
        }

        /// <summary>Gets or sets the DF name of the application to create, 1 to 16 bytes as hexadecimal digits (<c>D2760000850101</c>); <see langword="null"/> when none was typed.</summary>
        public string? IsoAppDfName
        {
            get => isoAppDfName;
            set
            {
                isoAppDfName = Normalized(value);
                IsValidIsoAppDfName = isoAppDfName == null
                    ? null
                    : DesfireIsoNames.TryParseDfName(isoAppDfName, out var bytes) && bytes.Length >= 1 && bytes.Length <= DesfireIsoNames.MaxDfNameLength;
                OnPropertyChanged(nameof(IsoAppDfName));
            }
        }

        /// <summary>Gets or sets the ISO file ID of the file to create, 4 hexadecimal digits (<c>E104</c>); <see langword="null"/> when none was typed.</summary>
        public string? IsoNewFileId
        {
            get => isoNewFileId;
            set
            {
                isoNewFileId = Normalized(value);
                IsValidIsoNewFileId = isoNewFileId == null ? null : IsUsableFileId(isoNewFileId);
                OnPropertyChanged(nameof(IsoNewFileId));
            }
        }

        /// <summary>Gets or sets whether the ISO ID of the DF is usable: <see langword="null"/> for an empty box, which is no error.</summary>
        [XmlIgnore]
        public bool? IsValidIsoAppFileId
        {
            get => isValidIsoAppFileId;
            set
            {
                isValidIsoAppFileId = value;
                OnPropertyChanged(nameof(IsValidIsoAppFileId));
            }
        }

        private bool? isValidIsoAppFileId;

        /// <summary>Gets or sets whether the DF name is usable: <see langword="null"/> for an empty box, which is no error.</summary>
        [XmlIgnore]
        public bool? IsValidIsoAppDfName
        {
            get => isValidIsoAppDfName;
            set
            {
                isValidIsoAppDfName = value;
                OnPropertyChanged(nameof(IsValidIsoAppDfName));
            }
        }

        private bool? isValidIsoAppDfName;

        /// <summary>Gets or sets whether the ISO file ID of the file is usable: <see langword="null"/> for an empty box, which is no error.</summary>
        [XmlIgnore]
        public bool? IsValidIsoNewFileId
        {
            get => isValidIsoNewFileId;
            set
            {
                isValidIsoNewFileId = value;
                OnPropertyChanged(nameof(IsValidIsoNewFileId));
            }
        }

        private bool? isValidIsoNewFileId;

        /// <summary>Gets whether something was typed for the ISO names of the new application.</summary>
        [XmlIgnore]
        internal bool HasApplicationIsoNames => isoAppFileId != null || isoAppDfName != null;

        /// <summary>
        /// Works out the ISO names of the new application from what was typed.
        /// </summary>
        /// <param name="names">The names, when they can be used.</param>
        /// <param name="problem">Why not, otherwise: a fixed token (never the text that was typed).</param>
        /// <returns><see langword="true"/> when the names can be used; <see langword="false"/> also when none were typed.</returns>
        internal bool TryGetApplicationIsoNames(out DesfireIsoNames? names, out DesfireIsoNamesProblem problem)
        {
            names = null;
            problem = DesfireIsoNamesProblem.None;
            ushort? fileId = null;
            byte[]? dfName = null;

            if (isoAppFileId != null)
            {
                if (!DesfireIsoNames.TryParseFileId(isoAppFileId, out var parsed))
                {
                    problem = DesfireIsoNamesProblem.FileIdMissing;

                    return false;
                }

                fileId = parsed;
            }

            if (isoAppDfName != null)
            {
                if (!DesfireIsoNames.TryParseDfName(isoAppDfName, out var bytes))
                {
                    problem = DesfireIsoNamesProblem.DfNameLength;

                    return false;
                }

                dfName = bytes;
            }

            var candidate = new DesfireIsoNames(fileId, dfName);
            problem = candidate.Check(forApplication: true);

            if (problem != DesfireIsoNamesProblem.None)
            {
                return false;
            }

            names = candidate;

            return true;
        }

        /// <summary>Works out the ISO file ID of the new file from what was typed.</summary>
        /// <param name="fileId">The ISO file ID, when it can be used.</param>
        /// <returns><see langword="true"/> when it can be used; <see langword="false"/> also when none was typed.</returns>
        internal bool TryGetFileIsoId(out ushort fileId)
        {
            fileId = 0;

            return isoNewFileId != null
                && DesfireIsoNames.TryParseFileId(isoNewFileId, out fileId)
                && !DesfireIsoNames.IsReserved(fileId);
        }

        // A box that holds nothing but white space is empty, and an empty box is saved as nothing.
        private static string? Normalized(string? typed) => string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();

        private static bool IsUsableFileId(string typed) => DesfireIsoNames.TryParseFileId(typed, out var fileId) && !DesfireIsoNames.IsReserved(fileId);
    }
}
