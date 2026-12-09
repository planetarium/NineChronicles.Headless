using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Bencodex.Types;
using Lib9c;
using Libplanet.Blockchain;
using Libplanet.Blockchain.Policies;
using Libplanet.Crypto;
using Libplanet.Types.Assets;
using Libplanet.Types.Tx;
using Moq;
using Xunit;

namespace NineChronicles.Headless.Tests
{
    public class MinGasPriceStagePolicyTest
    {
        // 0.00001 Mead
        private static readonly BigInteger MinRaw = BigInteger.Pow(10, 13);

#pragma warning disable CS0618 // Legacy currencies, the same kind as NCG and Mead.
        private static readonly Currency NCG = Currency.Legacy("NCG", 2, null);
#pragma warning restore CS0618

        private readonly Mock<IStagePolicy> _inner = new Mock<IStagePolicy>();

        public MinGasPriceStagePolicyTest()
        {
            _inner
                .Setup(p => p.Stage(It.IsAny<BlockChain>(), It.IsAny<Transaction>()))
                .Returns(true);
        }

        public static IEnumerable<object?[]> StageCases() => new[]
        {
            // price (raw Mead; null = no gas at all), gasLimit, expected
            new object?[] { null, null, false },
            new object?[] { "0", 1L, false },
            new object?[] { "1", 1L, false },
            new object?[] { (MinRaw - 1).ToString(), 1L, false },
            new object?[] { MinRaw.ToString(), 1L, true },
            new object?[] { (MinRaw + 1).ToString(), 1L, true },
            new object?[] { (MinRaw * 100).ToString(), 4L, true },
            new object?[] { MinRaw.ToString(), 0L, false },
            new object?[] { MinRaw.ToString(), 4L, true },
        };

        [Theory]
        [MemberData(nameof(StageCases))]
        public void Stage(string? rawPrice, long? gasLimit, bool expected)
        {
            var policy = new MinGasPriceStagePolicy(_inner.Object, MinGasPriceStagePolicy.DefaultMinGasPrice);
            var tx = MakeTx(rawPrice is null ? (FungibleAssetValue?)null : Mead(rawPrice), gasLimit);

            Assert.Equal(expected, policy.Stage(null!, tx));
            Assert.Equal(expected ? 0 : 1, policy.RejectedCount);
            _inner.Verify(p => p.Stage(It.IsAny<BlockChain>(), tx), expected ? Times.Once() : Times.Never());
            _inner.Verify(p => p.Ignore(It.IsAny<BlockChain>(), tx.Id), expected ? Times.Never() : Times.Once());
        }

        [Fact]
        public void Stage_RejectsNonMeadCurrency()
        {
            var policy = new MinGasPriceStagePolicy(_inner.Object, MinGasPriceStagePolicy.DefaultMinGasPrice);

            // Large enough in raw value, but not Mead.
            var ncgTx = MakeTx(FungibleAssetValue.FromRawValue(NCG, MinRaw * 100), 1);
            Assert.False(policy.Stage(null!, ncgTx));

            // Same ticker and decimal places as Mead but with a minter: a different currency.
#pragma warning disable CS0618
            var fakeMead = Currency.Legacy("Mead", 18, new PrivateKey().Address);
#pragma warning restore CS0618
            var fakeMeadTx = MakeTx(FungibleAssetValue.FromRawValue(fakeMead, MinRaw * 100), 1);
            Assert.False(policy.Stage(null!, fakeMeadTx));

            Assert.Equal(2, policy.RejectedCount);
            _inner.Verify(p => p.Stage(It.IsAny<BlockChain>(), It.IsAny<Transaction>()), Times.Never());
        }

        [Fact]
        public void Stage_PassesInnerResultThrough()
        {
            _inner
                .Setup(p => p.Stage(It.IsAny<BlockChain>(), It.IsAny<Transaction>()))
                .Returns(false);
            var policy = new MinGasPriceStagePolicy(_inner.Object, MinGasPriceStagePolicy.DefaultMinGasPrice);

            Assert.False(policy.Stage(null!, MakeTx(Mead(MinRaw.ToString()), 1)));
            Assert.Equal(0, policy.RejectedCount);
        }

        [Fact]
        public void Disabled_WhenMinimumIsZero()
        {
            var policy = new MinGasPriceStagePolicy(_inner.Object, MinGasPriceStagePolicy.ParseMinGasPrice("0"));
            Assert.False(policy.Enabled);

            var txs = new[]
            {
                MakeTx(null, null),
                MakeTx(Mead("0"), 0),
                MakeTx(Mead("1"), 1),
                MakeTx(FungibleAssetValue.FromRawValue(NCG, 1), 1),
            };

            foreach (var tx in txs)
            {
                Assert.True(policy.Stage(null!, tx));
            }

            _inner.Setup(p => p.Iterate(It.IsAny<BlockChain>(), It.IsAny<bool>())).Returns(txs);
            Assert.Equal(txs, policy.Iterate(null!));
            Assert.Equal(0, policy.RejectedCount);
            _inner.Verify(p => p.Ignore(It.IsAny<BlockChain>(), It.IsAny<TxId>()), Times.Never());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Iterate_FiltersSameConditions(bool filtered)
        {
            var policy = new MinGasPriceStagePolicy(_inner.Object, MinGasPriceStagePolicy.DefaultMinGasPrice);

            var good = new[]
            {
                MakeTx(Mead(MinRaw.ToString()), 1),
                MakeTx(Mead((MinRaw + 1).ToString()), 4),
            };
            var bad = new[]
            {
                MakeTx(null, null),
                MakeTx(Mead("0"), 1),
                MakeTx(Mead("1"), 1),
                MakeTx(Mead((MinRaw - 1).ToString()), 4),
                MakeTx(Mead(MinRaw.ToString()), 0),
                MakeTx(FungibleAssetValue.FromRawValue(NCG, MinRaw), 1),
            };
            _inner
                .Setup(p => p.Iterate(It.IsAny<BlockChain>(), filtered))
                .Returns(bad.Concat(good).ToArray());

            var result = policy.Iterate(null!, filtered).ToArray();

            Assert.Equal(good.Select(t => t.Id).ToHashSet(), result.Select(t => t.Id).ToHashSet());
            Assert.Equal(2, result.Length);
        }

        [Fact]
        public void OtherMembersAreDelegated()
        {
            var policy = new MinGasPriceStagePolicy(_inner.Object, MinGasPriceStagePolicy.DefaultMinGasPrice);
            var tx = MakeTx(null, null);
            var address = new PrivateKey().Address;
            _inner.Setup(p => p.Unstage(null!, tx.Id)).Returns(true);
            _inner.Setup(p => p.Ignores(null!, tx.Id)).Returns(true);
            _inner.Setup(p => p.Get(null!, tx.Id, false)).Returns(tx);
            _inner.Setup(p => p.GetNextTxNonce(null!, address)).Returns(42);

            Assert.True(policy.Unstage(null!, tx.Id));
            Assert.True(policy.Ignores(null!, tx.Id));
            Assert.Same(tx, policy.Get(null!, tx.Id, false));
            Assert.Equal(42, policy.GetNextTxNonce(null!, address));
            policy.Ignore(null!, tx.Id);
            _inner.Verify(p => p.Ignore(null!, tx.Id), Times.Once());
        }

        [Theory]
        [InlineData(null, "10000000000000")]
        [InlineData("", "10000000000000")]
        [InlineData("0.00001", "10000000000000")]
        [InlineData("0.0001", "100000000000000")]
        [InlineData("0", "0")]
        public void ParseMinGasPrice(string? value, string expectedRaw)
        {
            var parsed = MinGasPriceStagePolicy.ParseMinGasPrice(value);
            Assert.Equal(Currencies.Mead, parsed.Currency);
            Assert.Equal(BigInteger.Parse(expectedRaw), parsed.RawValue);
        }

        [Theory]
        [InlineData("-0.00001")]
        [InlineData("abc")]
        public void ParseMinGasPrice_Invalid(string value)
        {
            Assert.ThrowsAny<Exception>(() => MinGasPriceStagePolicy.ParseMinGasPrice(value));
        }

        [Fact]
        public void Constructor_RejectsNonMeadMinimum()
        {
            Assert.Throws<ArgumentException>(
                () => new MinGasPriceStagePolicy(_inner.Object, FungibleAssetValue.FromRawValue(NCG, 1)));
        }

        [Fact]
        public void DefaultMinGasPrice_Matches_BlockRule()
        {
            Assert.Equal(
                Nekoyume.Blockchain.Policy.MinGasPricePolicy.MinimumGasPrice,
                (long)MinGasPriceStagePolicy.DefaultMinGasPrice.RawValue);
        }

        private static FungibleAssetValue Mead(string raw) =>
            FungibleAssetValue.FromRawValue(Currencies.Mead, BigInteger.Parse(raw));

        private static Transaction MakeTx(FungibleAssetValue? maxGasPrice, long? gasLimit) =>
            Transaction.Create(
                0,
                new PrivateKey(),
                null,
                Array.Empty<IValue>(),
                maxGasPrice,
                gasLimit);
    }
}
