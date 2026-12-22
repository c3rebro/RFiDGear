using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Infrastructure.ReaderProviders;

namespace RFiDGear.Tests.Reader
{
    /// <summary>
    /// An Elatec reader with a tag on it that talks ISO 14443-4 (a DESFire card with the NDEF application, say), in memory: the search
    /// finds it, and every frame goes to a function that answers it. Every frame is recorded.
    /// </summary>
    internal sealed class Type4TestReader : ElatecNetProvider
    {
        public Type4TestReader(Func<byte[], byte[]> answer = null)
        {
            Answer = answer ?? (_ => new byte[] { 0x90, 0x00 });
        }

        public Func<byte[], byte[]> Answer { get; set; }

        public bool Connected { get; set; } = true;

        public bool TagOnReader { get; set; } = true;

        public bool IsIso14443A { get; set; } = true;

        public byte? Sak { get; set; } = 0x20;

        public byte[] Uid { get; set; } = { 0x04, 0x7D, 0x03, 0xB2, 0xD7, 0x38, 0x84 };

        public Exception SearchThrows { get; set; }

        public Exception ExchangeThrows { get; set; }

        public List<string> Frames { get; } = new List<string>();

        public int Searches { get; private set; }

        public override bool IsConnected => Connected;

        public SemaphoreSlim PortLock => ClassicGate;

        internal override Task<CardLinkSighting> SearchCardForLinkAsync()
        {
            Searches++;

            if (SearchThrows != null)
            {
                throw SearchThrows;
            }

            return Task.FromResult(TagOnReader
                ? new CardLinkSighting(true, IsIso14443A, Convert.ToHexString(Uid), Sak)
                : new CardLinkSighting(false, false, string.Empty, null));
        }

        internal override Task<byte[]> ExchangeIso14443_4Async(byte[] frame)
        {
            Frames.Add(Convert.ToHexString(frame));

            if (ExchangeThrows != null)
            {
                throw ExchangeThrows;
            }

            return Task.FromResult(TagOnReader ? Answer(frame) : null);
        }
    }
}