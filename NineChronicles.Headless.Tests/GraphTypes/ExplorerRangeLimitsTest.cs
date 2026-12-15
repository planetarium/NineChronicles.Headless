using System.Collections.Generic;
using System.Threading.Tasks;
using GraphQL;
using Libplanet.Explorer.Schemas;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace NineChronicles.Headless.Tests.GraphTypes
{
    public class ExplorerRangeLimitsTest
    {
        private readonly LibplanetExplorerSchema _schema;

        public ExplorerRangeLimitsTest()
        {
            var services = new ServiceCollection();
            services.AddSingleton(GraphQLTestUtils.CreateStandaloneContext());
            services.AddLibplanetExplorer();
            _schema = services.BuildServiceProvider().GetRequiredService<LibplanetExplorerSchema>();
        }

        [Theory]
        [InlineData("blocks { index }")]
        [InlineData("blocks(limit: 0) { index }")]
        [InlineData("blocks(limit: 1) { index }")]
        [InlineData("blocks(desc: true, limit: 1) { index }")]
        [InlineData("blocks(offset: 0, limit: 100) { index }")]
        public async Task BlocksWithinLimit(string field)
        {
            var result = await ExecuteAsync($"{{ blockQuery {{ {field} }} }}");
            Assert.Null(result.Errors);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(ExplorerRangeLimits.MaxBlocksLimit + 1)]
        [InlineData(int.MaxValue)]
        public async Task BlocksRejectsOutOfRangeLimit(int limit)
        {
            var result = await ExecuteAsync($"{{ blockQuery {{ blocks(limit: {limit}) {{ index }} }} }}");
            var error = Assert.Single(result.Errors!);
            Assert.Contains("limit must be between 0 and", error.Message);
        }

        [Fact]
        public async Task BlocksRejectsOutOfRangeLimitFromVariable()
        {
            var result = await ExecuteAsync(
                "query($limit: Int) { blockQuery { blocks(limit: $limit) { index } } }",
                new Inputs(new Dictionary<string, object>
                {
                    ["limit"] = ExplorerRangeLimits.MaxBlocksLimit + 1,
                }));
            var error = Assert.Single(result.Errors!);
            Assert.Contains("limit must be between 0 and", error.Message);
        }

        [Theory]
        [InlineData("transactions(limit: 1) { id }")]
        [InlineData("transactions(desc: true, limit: 100) { id }")]
        [InlineData("stagedTransactions { id }")]
        public async Task TransactionsWithinLimit(string field)
        {
            var result = await ExecuteAsync($"{{ transactionQuery {{ {field} }} }}");
            Assert.Null(result.Errors);
        }

        [Theory]
        [InlineData("transactions { id }", "limit is required")]
        [InlineData("transactions(desc: true) { id }", "limit is required")]
        [InlineData("transactions(limit: 101) { id }", "limit must not exceed")]
        public async Task TransactionsRejectsMissingOrLargeLimit(string field, string message)
        {
            var result = await ExecuteAsync($"{{ transactionQuery {{ {field} }} }}");
            var error = Assert.Single(result.Errors!);
            Assert.Contains(message, error.Message);
        }

        private Task<ExecutionResult> ExecuteAsync(string query, Inputs? variables = null) =>
            new DocumentExecuter().ExecuteAsync(new ExecutionOptions
            {
                Query = query,
                Schema = _schema,
                Inputs = variables,
            });
    }
}
