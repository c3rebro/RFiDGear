#nullable enable
using RFiDGear.Contracts;
using RFiDGear.Infrastructure.ReaderProviders;

using System;
using System.Threading;
using System.Threading.Tasks;

namespace RFiDGear.Infrastructure.ExtensionHost
{
    /// <summary>
    /// The <see cref="ICardLinkProvider"/> of the application: it asks the reader that RFiDGear uses now (it can change while the
    /// program runs, so it is asked every time) to open the link. It holds no logic of its own.
    /// </summary>
    internal sealed class ReaderDeviceCardLinkProvider : ICardLinkProvider
    {
        private readonly Func<ReaderDevice?> _currentReader;

        /// <param name="currentReader">Gives the reader that is in use, or <c>null</c> when there is none.</param>
        public ReaderDeviceCardLinkProvider(Func<ReaderDevice?> currentReader)
        {
            _currentReader = currentReader ?? throw new ArgumentNullException(nameof(currentReader));
        }

        /// <inheritdoc/>
        public Task<CardLinkOpenResult> OpenAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var reader = _currentReader();

            return reader == null
                ? Task.FromResult(new CardLinkOpenResult(CardSessionOpenStatus.NoReader))
                : reader.OpenCardLinkAsync(ct);
        }
    }
}