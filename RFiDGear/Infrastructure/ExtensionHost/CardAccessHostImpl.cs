#nullable enable
using RFiDGear.Contracts;

using Serilog;

using System;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Infrastructure.ExtensionHost
{
    /// <summary>
    /// <see cref="ICardAccessHost"/>: opens a session on the card that is on the reader, under the same rules as every other use
    /// of the reader. It takes the reader gate first (so a poll that finds the reader taken never touches the coordinator, as in a
    /// scan) and then the card-operation slot of the <see cref="ExtensionOperationCoordinator"/>, which refuses when the trial of
    /// the Store edition has ended. Both are held until the session is disposed. What a session may do is decided by
    /// <see cref="Type4TagSessionImpl"/> and <see cref="Type2TagSessionImpl"/>; the reader behind it is an
    /// <see cref="ICardLinkProvider"/>.
    /// </summary>
    internal sealed class CardAccessHostImpl : ICardAccessHost
    {
        private static ILogger Logger => Log.ForContext<CardAccessHostImpl>();

        private readonly ExtensionOperationCoordinator? _coordinator;
        private readonly ReaderAccessGate? _gate;
        private readonly Func<bool?>? _isReaderBusy;
        private readonly Action<bool?>? _setReaderBusy;
        private ICardLinkProvider _provider;

        /// <param name="coordinator">Keeps a session apart from loads, runs, project edits and scans; none when omitted.</param>
        /// <param name="gate">Keeps a session apart from the reads of the main window and from scans; none when omitted.</param>
        /// <param name="provider">The reader behind the sessions; none (every request answers that the reader cannot) when omitted.</param>
        /// <param name="isReaderBusy">
        /// Whether the main window says that the reader is in use. Some commands of the window (the quick check, a read, a task
        /// dialog) work on the reader without the coordinator and without the gate for most of the time and say so only with this flag
        /// (the SAM setup asks the same question); a session is refused as busy while it is <c>true</c>. None when omitted.
        /// </param>
        /// <param name="setReaderBusy">
        /// Tells the main window that the reader is in use while a session is open, and that it is free again when it ends. None when
        /// omitted.
        /// </param>
        public CardAccessHostImpl(
            ExtensionOperationCoordinator? coordinator = null,
            ReaderAccessGate? gate = null,
            ICardLinkProvider? provider = null,
            Func<bool?>? isReaderBusy = null,
            Action<bool?>? setReaderBusy = null)
        {
            _coordinator = coordinator;
            _gate = gate;
            _provider = provider ?? NullCardLinkProvider.Instance;
            _isReaderBusy = isReaderBusy;
            _setReaderBusy = setReaderBusy;
        }

        /// <summary>
        /// Gets or sets the reader behind the sessions. The application sets it once its reader is wired; sessions that are already
        /// open keep the link they have.
        /// </summary>
        internal ICardLinkProvider Provider
        {
            get => Volatile.Read(ref _provider);
            set => Volatile.Write(ref _provider, value ?? NullCardLinkProvider.Instance);
        }

        /// <inheritdoc/>
        public async Task<CardSessionOpenResult> OpenSessionAsync(CardSessionRequest? request = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var expected = NormalizeUid(request?.ExpectedUid, nameof(request));

            var gateTaken = false;
            var slotTaken = false;
            var flagSet = false;
            try
            {
                // The gate first, as a scan does: a request that finds the reader taken never touches the coordinator, and so
                // never makes a load, a run or an edit that arrives at that moment look busy.
                if (_gate != null)
                {
                    if (!_gate.TryEnter())
                    {
                        return new CardSessionOpenResult(CardSessionOpenStatus.Busy);
                    }

                    gateTaken = true;
                }

                if (_coordinator != null)
                {
                    if (!_coordinator.TryBeginCardOperation())
                    {
                        // A trial that has ended is told as such, whatever else is going on.
                        return new CardSessionOpenResult(_coordinator.ExecutionBlocked ? CardSessionOpenStatus.Blocked : CardSessionOpenStatus.Busy);
                    }

                    slotTaken = true;
                }

                // Asked after the slot and the gate are ours, as the SAM setup does, so that nothing starts between the question and
                // the first use. A command of the window that uses the reader without either (the quick check) says so with this flag.
                if (_isReaderBusy != null && _isReaderBusy() == true)
                {
                    return new CardSessionOpenResult(CardSessionOpenStatus.Busy);
                }

                if (_setReaderBusy != null)
                {
                    _setReaderBusy(true);
                    flagSet = true;
                }

                // Copies, because the flags below are cleared once the session owns the gate and the slot: the callback must still
                // know what to give back when the session is disposed.
                var heldGate = gateTaken;
                var heldSlot = slotTaken;
                var heldFlag = flagSet;
                var opened = await OpenLinkAsync(expected, ct, () => Release(heldGate, heldSlot, heldFlag)).ConfigureAwait(false);
                if (opened.IsOpened)
                {
                    // The session owns the gate, the slot and the flag now and gives them back when it is disposed.
                    gateTaken = false;
                    slotTaken = false;
                    flagSet = false;
                }

                return opened;
            }
            finally
            {
                Release(gateTaken, slotTaken, flagSet);
            }
        }

        /// <summary>
        /// Opens a session for a task that runs inside a run of the application. The run holds the execution slot and the reader
        /// already, so this takes neither (and the session gives back nothing); the session is bound to the card that the run
        /// reads, and any other card is refused.
        /// </summary>
        /// <param name="runCardUid">The UID of the card of the run, hex.</param>
        /// <param name="ct">Cancels the attempt if the reader has not been asked yet.</param>
        /// <returns>The answer; the session ends with the run and must be disposed by whoever opened it.</returns>
        internal Task<CardSessionOpenResult> OpenForRunAsync(string runCardUid, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var expected = NormalizeUid(runCardUid ?? throw new ArgumentNullException(nameof(runCardUid)), nameof(runCardUid));

            return OpenLinkAsync(expected, ct, release: null);
        }

        private async Task<CardSessionOpenResult> OpenLinkAsync(string? expectedUid, CancellationToken ct, Action? release)
        {
            CardLinkOpenResult opened;
            try
            {
                opened = await Provider.OpenAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Only the type: the text of a reader exception can name the reader or the card.
                Logger.Warning("A card link provider threw while a session was opened. {ExceptionType}", ex.GetType().Name);
                return new CardSessionOpenResult(CardSessionOpenStatus.Failed);
            }

            if (opened.Status != CardSessionOpenStatus.Opened || opened.Link == null)
            {
                return new CardSessionOpenResult(opened.Status == CardSessionOpenStatus.Opened ? CardSessionOpenStatus.Failed : opened.Status);
            }

            var link = opened.Link;
            var keep = false;
            try
            {
                if (!IsConsistent(link))
                {
                    Logger.Warning("A card link did not match its kind. {Kind}", link.Kind);
                    return new CardSessionOpenResult(CardSessionOpenStatus.Failed);
                }

                if (expectedUid != null && !string.Equals(SafeUid(link.Uid), expectedUid, StringComparison.Ordinal))
                {
                    return new CardSessionOpenResult(CardSessionOpenStatus.UidMismatch);
                }

                var session = new CardSessionImpl(link, release);
                keep = true;

                return new CardSessionOpenResult(CardSessionOpenStatus.Opened, session);
            }
            finally
            {
                if (!keep)
                {
                    link.Dispose();
                }
            }
        }

        private static bool IsConsistent(ICardLink link)
        {
            return link.Kind switch
            {
                CardSessionKind.Iso14443Part4 => link.Type4 != null && link.Type2 == null,
                CardSessionKind.Type2 => link.Type2 != null && link.Type4 == null,
                _ => false,
            };
        }

        // Whatever the notification of the window does, the slot and the gate are given back, and Dispose of a session never throws
        // because of it. Only a flag that this host set is cleared: when the window said that it uses the reader, that flag is the
        // window's, and a session that was refused must not tell it that the reader is free.
        private void Release(bool gateTaken, bool slotTaken, bool flagSet)
        {
            try
            {
                if (flagSet)
                {
                    try
                    {
                        _setReaderBusy!(false);
                    }
                    catch (Exception ex)
                    {
                        Logger.Warning("The busy notification of the window threw. {ExceptionType}", ex.GetType().Name);
                    }
                }
            }
            finally
            {
                try
                {
                    if (slotTaken)
                    {
                        _coordinator!.EndCardOperation();
                    }
                }
                finally
                {
                    if (gateTaken)
                    {
                        _gate!.Exit();
                    }
                }
            }
        }

        // Hex, upper case, without separators; null stays null. A text that is not a UID is the caller's mistake, not an answer.
        internal static string? NormalizeUid(string? uid, string parameterName)
        {
            if (uid == null)
            {
                return null;
            }

            var text = new StringBuilder(uid.Length);
            foreach (var c in uid)
            {
                if (c == ' ' || c == ':' || c == '-')
                {
                    continue;
                }

                if (!Uri.IsHexDigit(c))
                {
                    throw new ArgumentException("The UID is not a hex string.", parameterName);
                }

                text.Append(char.ToUpper(c, CultureInfo.InvariantCulture));
            }

            if (text.Length == 0 || text.Length % 2 != 0)
            {
                throw new ArgumentException("The UID is not a hex string of whole bytes.", parameterName);
            }

            return text.ToString();
        }

        // The UID of a link, in the same form; a provider that reports something odd matches nothing.
        private static string? SafeUid(string uid)
        {
            try
            {
                return NormalizeUid(uid, nameof(uid));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// <see cref="ICardSession"/>: owns the link and, when the session was opened for an extension on its own, the reader gate and
    /// the card-operation slot, and gives them back exactly once when it is disposed (after a call that is on the wire has ended).
    /// </summary>
    internal sealed class CardSessionImpl : ICardSession
    {
        private readonly ICardLink _link;
        private readonly CardSessionCalls _calls = new CardSessionCalls();
        private Action? _release;
        private int _disposed;

        public CardSessionImpl(ICardLink link, Action? release)
        {
            _link = link ?? throw new ArgumentNullException(nameof(link));
            _release = release;
            Uid = link.Uid;
            ChipTypeName = link.ChipTypeName;
            Kind = link.Kind;
            Type4 = link.Type4 != null ? new Type4TagSessionImpl(link.Type4, _calls) : null;
            Type2 = link.Type2 != null ? new Type2TagSessionImpl(link.Type2, _calls) : null;
        }

        /// <inheritdoc/>
        public string Uid { get; }

        /// <inheritdoc/>
        public string ChipTypeName { get; }

        /// <inheritdoc/>
        public CardSessionKind Kind { get; }

        /// <inheritdoc/>
        public IType4TagSession? Type4 { get; }

        /// <inheritdoc/>
        public IType2TagSession? Type2 { get; }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                _calls.Close();
            }
            finally
            {
                try
                {
                    _link.Dispose();
                }
                finally
                {
                    var release = Interlocked.Exchange(ref _release, null);
                    release?.Invoke();
                }
            }
        }
    }
}
