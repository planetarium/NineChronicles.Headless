using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Lib9c;
using Libplanet.Blockchain;
using Libplanet.Blockchain.Policies;
using Libplanet.Crypto;
using Libplanet.Types.Assets;
using Libplanet.Types.Tx;
using Serilog;

namespace NineChronicles.Headless
{
    /// <summary>
    /// An <see cref="IStagePolicy"/> decorator that keeps transactions whose gas settings are
    /// below the node's minimum out of the stage (and out of <see cref="Iterate"/>, so that they
    /// are neither proposed nor re-broadcast by this node).
    /// <para>
    /// This is a staging policy.  Block validation is a separate rule in Lib9c
    /// (<c>MinGasPricePolicy</c>), which rejects such transactions on Odin and Heimdall from
    /// its start index.  This policy keeps them out of the stage on any network.
    /// </para>
    /// <para>
    /// A transaction is refused when any of the following holds:
    /// <list type="bullet">
    /// <item><description><see cref="Transaction.MaxGasPrice"/> is <see langword="null"/>.
    /// </description></item>
    /// <item><description>The gas price currency is not <see cref="Currencies.Mead"/>.
    /// </description></item>
    /// <item><description>The gas price is less than the configured minimum.</description></item>
    /// <item><description><see cref="Transaction.GasLimit"/> is <see langword="null"/> or less
    /// than 1.</description></item>
    /// </list>
    /// A zero minimum disables the check entirely.
    /// </para>
    /// </summary>
    public class MinGasPriceStagePolicy : IStagePolicy
    {
        /// <summary>
        /// The default minimum gas price, in Mead units (0.00001 Mead = raw 10^13).
        /// </summary>
        public const string DefaultMinGasPriceString = "0.00001";

        private const long LogIntervalMilliseconds = 10_000;

        private readonly IStagePolicy _inner;
        private long _rejectedCount;
        private long _suppressedSinceLastLog;
        private long _lastLogTick = -LogIntervalMilliseconds;

        public MinGasPriceStagePolicy(IStagePolicy inner, FungibleAssetValue minGasPrice)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));

            if (!minGasPrice.Currency.Equals(Currencies.Mead))
            {
                throw new ArgumentException(
                    $"The minimum gas price must be in {Currencies.Mead}: {minGasPrice}",
                    nameof(minGasPrice));
            }

            if (minGasPrice.Sign < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(minGasPrice),
                    $"The minimum gas price must not be negative: {minGasPrice}");
            }

            MinGasPrice = minGasPrice;
        }

        public static FungibleAssetValue DefaultMinGasPrice =>
            FungibleAssetValue.Parse(Currencies.Mead, DefaultMinGasPriceString);

        /// <summary>
        /// Gets the minimum gas price.  Zero means the check is disabled.
        /// </summary>
        public FungibleAssetValue MinGasPrice { get; }

        public bool Enabled => MinGasPrice.Sign > 0;

        /// <summary>
        /// Gets the number of transactions refused by <see cref="Stage"/> since the node started.
        /// </summary>
        public long RejectedCount => Interlocked.Read(ref _rejectedCount);

        /// <summary>
        /// Parses a minimum gas price written in Mead units (e.g. <c>0.00001</c>).
        /// <see langword="null"/> or blank falls back to <see cref="DefaultMinGasPrice"/>;
        /// <c>0</c> disables the check.
        /// </summary>
        /// <param name="value">The configured value, in Mead units.</param>
        /// <returns>The minimum gas price in <see cref="Currencies.Mead"/>.</returns>
        public static FungibleAssetValue ParseMinGasPrice(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return DefaultMinGasPrice;
            }

            var parsed = FungibleAssetValue.Parse(Currencies.Mead, value.Trim());
            if (parsed.Sign < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    $"The minimum gas price must not be negative: {value}");
            }

            return parsed;
        }

        /// <summary>
        /// Returns why the given transaction is refused, or <see langword="null"/> if it passes.
        /// </summary>
        /// <param name="transaction">The transaction to check.</param>
        /// <returns>A short reason, or <see langword="null"/> if the transaction passes.</returns>
        public string? GetRejectionReason(Transaction transaction)
        {
            if (!Enabled)
            {
                return null;
            }

            if (transaction.MaxGasPrice is not { } gasPrice)
            {
                return "no gas price";
            }

            if (!gasPrice.Currency.Equals(Currencies.Mead))
            {
                return "gas price currency is not Mead";
            }

            if (gasPrice < MinGasPrice)
            {
                return "gas price below minimum";
            }

            if (transaction.GasLimit is not { } gasLimit)
            {
                return "no gas limit";
            }

            if (gasLimit < 1)
            {
                return "gas limit below 1";
            }

            return null;
        }

        public bool Stage(BlockChain blockChain, Transaction transaction)
        {
            if (GetRejectionReason(transaction) is { } reason)
            {
                OnRejected(transaction, reason);

                // Mark as ignored so that the swarm does not fetch the same transaction again
                // whenever a peer advertises it (the same thing Libplanet does for transactions
                // that fail the block policy's ValidateNextBlockTx).
                _inner.Ignore(blockChain, transaction.Id);
                return false;
            }

            return _inner.Stage(blockChain, transaction);
        }

        public IEnumerable<Transaction> Iterate(BlockChain blockChain, bool filtered = true)
        {
            var txs = _inner.Iterate(blockChain, filtered);
            return Enabled ? txs.Where(tx => GetRejectionReason(tx) is null) : txs;
        }

        public bool Unstage(BlockChain blockChain, TxId id) => _inner.Unstage(blockChain, id);

        public void Ignore(BlockChain blockChain, TxId id) => _inner.Ignore(blockChain, id);

        public bool Ignores(BlockChain blockChain, TxId id) => _inner.Ignores(blockChain, id);

        public Transaction? Get(BlockChain blockChain, TxId id, bool filtered = true) =>
            _inner.Get(blockChain, id, filtered);

        public long GetNextTxNonce(BlockChain blockChain, Address address) =>
            _inner.GetNextTxNonce(blockChain, address);

        private void OnRejected(Transaction transaction, string reason)
        {
            long total = Interlocked.Increment(ref _rejectedCount);
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref _lastLogTick);

            // Log at most once per interval; count the rest so the rate is still visible.
            if (now - last < LogIntervalMilliseconds ||
                Interlocked.CompareExchange(ref _lastLogTick, now, last) != last)
            {
                Interlocked.Increment(ref _suppressedSinceLastLog);
                return;
            }

            long suppressed = Interlocked.Exchange(ref _suppressedSinceLastLog, 0);
            // Resolve the logger here rather than in a static field, so that it follows
            // Log.Logger even if this type is loaded before logging is configured.
            Log.ForContext<MinGasPriceStagePolicy>().Debug(
                "[MinGasPriceStagePolicy] Refused to stage a tx from {SignerPrefix}: {Reason} " +
                "(total refused: {Total}, not logged since last: {Suppressed})",
                transaction.Signer.ToString()[..10],
                reason,
                total,
                suppressed);
        }
    }
}
