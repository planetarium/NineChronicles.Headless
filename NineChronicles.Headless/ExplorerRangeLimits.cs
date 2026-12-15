using System;
using GraphQL;
using GraphQL.Resolvers;
using GraphQL.Types;
using Libplanet.Explorer.Queries;

namespace NineChronicles.Headless
{
    /// <summary>
    /// Adds upper bounds to the range queries of the Libplanet explorer schema
    /// (<c>blockQuery.blocks</c> and <c>transactionQuery.transactions</c>), which are served
    /// both at <c>/graphql/explorer</c> and under <c>chainQuery</c>.
    /// </summary>
    public static class ExplorerRangeLimits
    {
        /// <summary>
        /// The maximum <c>limit</c> of <c>blockQuery.blocks</c>.  When omitted, the explorer
        /// already uses 100.
        /// </summary>
        public const int MaxBlocksLimit = 100;

        /// <summary>
        /// The maximum <c>limit</c> of <c>transactionQuery.transactions</c>.
        /// </summary>
        public const int MaxTransactionsLimit = 100;

        public static BlockQuery Apply(BlockQuery blockQuery)
        {
            Guard(blockQuery, "blocks", context =>
            {
                int? limit = context.GetArgument<int?>("limit");
                if (limit is { } l && (l < 0 || l > MaxBlocksLimit))
                {
                    throw new ExecutionError(
                        $"limit must be between 0 and {MaxBlocksLimit}, but {l} was given.");
                }
            });

            return blockQuery;
        }

        public static TransactionQuery Apply(TransactionQuery transactionQuery)
        {
            Guard(transactionQuery, "transactions", context =>
            {
                int? limit = context.GetArgument<int?>("limit");
                if (limit is null)
                {
                    throw new ExecutionError(
                        $"limit is required and must not exceed {MaxTransactionsLimit}.");
                }

                if (limit > MaxTransactionsLimit)
                {
                    throw new ExecutionError(
                        $"limit must not exceed {MaxTransactionsLimit}, but {limit} was given.");
                }
            });

            return transactionQuery;
        }

        private static void Guard(
            IComplexGraphType graphType,
            string fieldName,
            Action<IResolveFieldContext> validate)
        {
            FieldType field = graphType.GetField(fieldName)
                ?? throw new InvalidOperationException(
                    $"{graphType.Name} has no field named {fieldName}.");
            IFieldResolver resolver = field.Resolver
                ?? throw new InvalidOperationException(
                    $"{graphType.Name}.{fieldName} has no resolver.");
            field.Resolver = new FuncFieldResolver<object?>(context =>
            {
                validate(context);
                return resolver.Resolve(context);
            });
        }
    }
}
