#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Tasks;

using RFiDGear.Infrastructure.AccessControl;
using RFiDGear.Infrastructure.Tasks;
using Serilog;

namespace RFiDGear.Infrastructure.ReaderProviders
{
    [SuppressMessage("Minor Code Smell", "S2333:Partial is gratuitous in this context", Justification = "The other half is ElatecNetProvider.cs; the analysis reads one file at a time and cannot see it.")]
    public partial class ElatecNetProvider
    {
        /// <summary>The bit of the SAK that says that the tag talks ISO 14443-4 (a DESFire card does).</summary>
        private const byte SakIsoDep = 0x20;

        /// <inheritdoc />
        /// <remarks>
        /// A TWN4 can, in one case: the card (or the application) must allow creating without authentication. The TWN4 has no call for
        /// ISO names in its own DESFire library, so the commands go to the card as plain native frames (<see cref="DesfireNativeFrames"/>)
        /// and carry no secure messaging. A card that asks for a key answers <see cref="ERROR.AuthFailure"/>, and the call says so.
        /// </remarks>
        public override bool SupportsDesfireIsoNames => true;

        /// <inheritdoc />
        /// <remarks>
        /// <paramref name="_piccMasterKey"/> is not used: with <paramref name="authenticateToPICCFirst"/> the call answers
        /// <see cref="ERROR.AuthFailure"/> at once and sends nothing (the task then asks again without authentication, which the card
        /// allows when it is blank or its PICC settings allow free creation). The card is selected at the PICC level first, so no
        /// authentication of an earlier call stays.
        /// </remarks>
        internal override async Task<OperationResult> CreateDesfireApplicationWithIsoNamesAsync(
            string _piccMasterKey, AccessControl.DESFireKeySettings _keySettingsTarget, DESFireKeyType _keyTypePiccMasterKey,
            DESFireKeyType _keyTypeTargetApplication, int _maxNbKeys, int _appID, AccessControl.DesfireIsoNames _isoNames, bool authenticateToPICCFirst)
        {
            var metadata = new Dictionary<string, string>
            {
                { "ApplicationId", _appID.ToString(CultureInfo.CurrentCulture) },
                { "MaxKeys", _maxNbKeys.ToString(CultureInfo.CurrentCulture) },
                { "AuthenticateToPICCFirst", authenticateToPICCFirst.ToString(CultureInfo.CurrentCulture) }
            };

            await _comPortLock.WaitAsync().ConfigureAwait(false);

            try
            {
                if (!IsConnected)
                {
                    return OperationResult.Failure(ERROR.TransportError, "Reader not connected", operation: nameof(CreateMifareDesfireApplicationWithIsoNames), metadata: metadata);
                }

                if (authenticateToPICCFirst)
                {
                    return OperationResult.Failure(
                        ERROR.AuthFailure,
                        "This reader creates an application with ISO names without authentication only; nothing was sent",
                        operation: nameof(CreateMifareDesfireApplicationWithIsoNames),
                        metadata: metadata);
                }

                if (!DesfireNativeFrames.TryCreateApplication(_appID, _keySettingsTarget, _keyTypeTargetApplication, _maxNbKeys, _isoNames, out var create)
                    || !DesfireNativeFrames.TrySelectApplication(0, out var selectPicc))
                {
                    return OperationResult.Failure(
                        ERROR.ProtocolConstraint,
                        "The application cannot be created with these values; nothing was sent",
                        operation: nameof(CreateMifareDesfireApplicationWithIsoNames),
                        metadata: metadata);
                }

                var error = await SendNativeFramesAsync(nameof(CreateMifareDesfireApplicationWithIsoNames), selectPicc, create).ConfigureAwait(false);

                return error == ERROR.NoError
                    ? OperationResult.Success(operation: nameof(CreateMifareDesfireApplicationWithIsoNames), wasAuthenticated: false, metadata: metadata)
                    : OperationResult.Failure(error, "Creating the application with ISO names failed", operation: nameof(CreateMifareDesfireApplicationWithIsoNames), metadata: metadata);
            }
            finally
            {
                _comPortLock.Release();
            }
        }

        /// <inheritdoc />
        /// <remarks>
        /// The key is not used: the application is selected and the file is created without authentication, which the application allows
        /// when its key settings say that creating needs no master key (the bit <c>0x04</c>, as a Type 4 tag is prepared). An application
        /// that asks for its master key answers <see cref="ERROR.AuthFailure"/>.
        /// </remarks>
        internal override async Task<ERROR> CreateDesfireFileWithIsoIdAsync(
            string _appMasterKey, DESFireKeyType _keyTypeAppMasterKey, FileType_MifareDesfireFileType _fileType, DESFireAccessRights _accessRights,
            EncryptionMode _encMode, int _appID, int _fileNo, int _fileSize, ushort _isoFileId)
        {
            await _comPortLock.WaitAsync().ConfigureAwait(false);

            try
            {
                if (!IsConnected)
                {
                    return ERROR.TransportError;
                }

                if (_appID < 1
                    || !DesfireNativeFrames.TrySelectApplication(_appID, out var selectApplication)
                    || !DesfireNativeFrames.TryCreateDataFile(_fileType, _fileNo, _isoFileId, _encMode, _accessRights, _fileSize, out var create))
                {
                    return ERROR.ProtocolConstraint;
                }

                return await SendNativeFramesAsync(nameof(CreateMifareDesfireFileWithIsoId), selectApplication, create).ConfigureAwait(false);
            }
            finally
            {
                _comPortLock.Release();
            }
        }

        /// <summary>
        /// Looks for the card once, and sends the native frames to it one after the other, each one once; the first answer that is not
        /// <c>00</c> ends the call with what <see cref="DesfireNativeFrames.ErrorOf"/> says. The caller holds the lock of the port.
        /// </summary>
        /// <param name="operation">The name of the operation, for the log.</param>
        /// <param name="frames">The frames, in order.</param>
        /// <returns>
        /// <see cref="ERROR.NoError"/> when every frame ended with <c>00</c>; <see cref="ERROR.TransportError"/> when there is no card or
        /// the reader gave no answer or failed (the outcome of the frame that went out last is then not known);
        /// <see cref="ERROR.ProtocolConstraint"/> when the tag does not talk ISO 14443-4 (nothing is sent to it).
        /// </returns>
        private async Task<ERROR> SendNativeFramesAsync(string operation, params byte[][] frames)
        {
            try
            {
                var sighting = await SearchCardForLinkAsync().ConfigureAwait(false);

                if (!sighting.TagFound)
                {
                    return ERROR.TransportError;
                }

                if (!sighting.IsIso14443A || sighting.Sak is not { } sak || (sak & SakIsoDep) == 0)
                {
                    return ERROR.ProtocolConstraint;
                }

                foreach (var frame in frames)
                {
                    var answer = await ExchangeIso14443_4Async(frame).ConfigureAwait(false);

                    if (answer is not { Length: > 0 })
                    {
                        return ERROR.TransportError;
                    }

                    var error = DesfireNativeFrames.ErrorOf(answer[0]);

                    if (error != ERROR.NoError)
                    {
                        // The status byte is no secret, and it is what tells a card that is full from one that wants a key.
                        Log.ForContext<ElatecNetProvider>().Warning("Elatec {Operation} ended with the card status {Status} ({Error}).", operation, answer[0].ToString("X2", CultureInfo.InvariantCulture), error);

                        return error;
                    }
                }

                return ERROR.NoError;
            }
            catch (Exception e)
            {
                // Only the type: the text of a reader exception can hold what the card sent.
                Log.ForContext<ElatecNetProvider>().Warning("Elatec {Operation} failed with {ExceptionType}.", operation, e.GetType().Name);

                return ERROR.TransportError;
            }
        }
    }
}
