using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NetStoneMCP.Model;
using NetStoneMCP.Services;
using NetStoneMCP.Tests.Helpers;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Services
{
    public class XIVAPIServiceTests
    {
        [Test]
        public async Task GetItemIdByNameAsync_ReturnsResults()
        {
            var dto = new XivapiSearchResultDto
            {
                Results = new List<XivapiResult>
                {
                    new XivapiResult { RowId = 1, Fields = new XivapiItemFields { Name = "Potion" } }
                }
            };
            var json = JsonSerializer.Serialize(dto);
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
            var client = new HttpClient(handler);
            var logger = new NullLogger<XIVAPIService>();
            var service = new XIVAPIService(client, logger);

            var result = await service.GetItemIdByNameAsync("Potion");

            Assert.IsNotNull(result);
            Assert.AreEqual(1, System.Linq.Enumerable.Count(result!));
            Assert.AreEqual("Potion", System.Linq.Enumerable.First(result!).Fields.Name);
        }

        [Test]
        public async Task GetRecipesByItemIdAsync_ReturnsMappedRecipes()
        {
            var dto = new XivapiRecipeSearchResponseDto
            {
                Results = new List<XivapiRecipeSearchEntryDto>
                {
                    new()
                    {
                        RowId = 1440,
                        Fields = new XivapiRecipeFields
                        {
                            AmountResult = 3,
                            ItemResult = new XivapiItemResultRef
                            {
                                Value = 4551,
                                Fields = new XivapiItemFields { Name = "Potion" }
                            },
                            RecipeLevelTable = new XivapiRecipeLevelTableRef
                            {
                                Value = 12,
                                Fields = new XivapiRecipeLevelFields { ClassJobLevel = 12 }
                            },
                            AmountIngredient = new List<int> { 1, 1, 0 },
                            Ingredient = new List<XivapiIngredientRef>
                            {
                                new() { Value = 5361, Fields = new XivapiItemFields { Name = "Water Shard" } },
                                new() { Value = 5056, Fields = new XivapiItemFields { Name = "Distilled Water" } },
                                new() { Value = 0 }
                            }
                        }
                    }
                }
            };

            var json = JsonSerializer.Serialize(dto);
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
            var client = new HttpClient(handler);
            var logger = new NullLogger<XIVAPIService>();
            var service = new XIVAPIService(client, logger);

            var result = await service.GetRecipesByItemIdAsync(4551);

            Assert.IsNotNull(result);
            var list = System.Linq.Enumerable.ToList(result!);
            Assert.AreEqual(1, list.Count);
            Assert.AreEqual("Potion", list[0].Name);
            Assert.AreEqual(4551, list[0].ItemResultTargetID);
            Assert.AreEqual(12, list[0].ClassJobLevel);
            Assert.AreEqual(2, list[0].Ingredients.Count);
            Assert.AreEqual("Water Shard", list[0].Ingredients[0].Name);
            Assert.AreEqual(1, list[0].Ingredients[0].Amount);
            Assert.AreEqual(5361, list[0].Ingredients[0].ID);
        }

        [Test]
        public void GetRecipesByItemIdAsync_WhenError_ThrowsUpstreamException()
        {
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            var client = new HttpClient(handler);
            var logger = new NullLogger<XIVAPIService>();
            var service = new XIVAPIService(client, logger);

            Assert.ThrowsAsync<UpstreamException>(() => service.GetRecipesByItemIdAsync(9999));
        }

        [Test]
        public async Task ResolveItemsAsync_OneExactRequest_FallsBackToFuzzyForUnmatched()
        {
            var urls = new List<string>();
            var handler = new FakeHttpMessageHandler(req =>
            {
                var url = System.Uri.UnescapeDataString(req.RequestUri!.ToString());
                urls.Add(url);
                // 精確比對（Name=）只找到 Potion；模糊搜尋（Name~）依關鍵字回候選
                var body = url.Contains("Name=\"") ? """{ "results": [ { "row_id": 4551, "fields": { "Name": "Potion" } } ] }"""
                    : url.Contains("hi-potion") ? """{ "results": [ { "row_id": 4603, "fields": { "Name": "Hi-Potion of Mind" } }, { "row_id": 4552, "fields": { "Name": "Hi-Potion" } } ] }"""
                    : """{ "results": [ { "row_id": 4553, "fields": { "Name": "Mega-Potion" } } ] }""";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            });
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance);

            var result = await service.ResolveItemsAsync(new[] { "Potion", "4555", "hi-potion", "Mega", "potion" });

            Assert.AreEqual(4551, result.Resolved["Potion"].ItemId);
            Assert.AreEqual(4555, result.Resolved["4555"].ItemId);      // 數字直接當 ID，不打 API
            Assert.AreEqual(4552, result.Resolved["hi-potion"].ItemId);   // 大小寫不同 → 模糊搜尋裡找到同名
            Assert.AreEqual("Mega-Potion", result.Unresolved["Mega"][0].Name); // 不完整 → 回候選
            Assert.AreEqual(4, result.Resolved.Count + result.Unresolved.Count); // "potion" 與 "Potion" 視為同一個
            Assert.AreEqual(1, urls.Count(u => u.Contains("Name=\"")));    // 所有名稱只做 1 次精確比對
            StringAssert.Contains("Name=\"Potion\" Name=\"hi-potion\" Name=\"Mega\"", urls[0]);
        }

        [Test]
        public void ResolveItemsAsync_UnmatchedBatchStopsAfterFiveFuzzyRequests()
        {
            var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"results":[]}""")
            });
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance);
            var error = Assert.ThrowsAsync<ModelContextProtocol.McpException>(() =>
                service.ResolveItemsAsync(Enumerable.Range(1, 100).Select(i => $"Unknown {i}")));

            Assert.AreEqual(6, handler.CallCount);
            StringAssert.Contains("item IDs", error!.Message);
        }

        [TestCase(HttpStatusCode.TooManyRequests)]
        [TestCase(HttpStatusCode.ServiceUnavailable)]
        public void ResolveItemsAsync_UpstreamFailureDoesNotTriggerFuzzyRequests(HttpStatusCode status)
        {
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(status));
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance);
            var error = Assert.ThrowsAsync<UpstreamException>(() => service.ResolveItemsAsync(["Potion", "Hi-Potion"]));

            Assert.AreEqual(1, handler.CallCount);
            Assert.AreEqual(status == HttpStatusCode.TooManyRequests, error!.RateLimited);
        }

        [Test]
        public void ResolveItemsAsync_CancellationStopsSearch()
        {
            using var cts = new CancellationTokenSource();
            var handler = new FakeHttpMessageHandler(_ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance);

            Assert.CatchAsync<OperationCanceledException>(() => service.ResolveItemsAsync(["Potion", "Hi-Potion"], cts.Token));
            Assert.AreEqual(1, handler.CallCount);
        }

        [Test]
        public async Task DuplicateExactNames_KeepCandidatesAndNeverCacheAnArbitraryId()
        {
            using var cache = new ToolCache();
            var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"results":[{"row_id":1,"fields":{"Name":"Ring"}},{"row_id":2,"fields":{"Name":"Ring"}}]}
                    """)
            });
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance, cache);
            foreach (var name in new[] { "Ring", "ring" })
            {
                var result = await service.ResolveItemsAsync([name]);
                Assert.IsEmpty(result.Resolved);
                CollectionAssert.AreEquivalent(new[] { 1, 2 }, result.Unresolved[name].Select(c => c.ItemId));
            }
        }

        [Test]
        public async Task CachedNames_OnlySendMissingNamesInTheNextBatch()
        {
            using var cache = new ToolCache();
            var queries = new List<string>();
            var handler = new FakeHttpMessageHandler(request =>
            {
                queries.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(queries.Count == 1
                        ? """{"results":[{"row_id":1,"fields":{"Name":"Potion"}}]}"""
                        : """{"results":[{"row_id":2,"fields":{"Name":"Ether"}}]}""")
                };
            });
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance, cache);
            await service.ResolveItemsAsync(["Potion"]);
            var batch = await service.ResolveItemsAsync(["Ether", " POTION ", "potion", "3"]);
            Assert.AreEqual(3, batch.Resolved.Count);
            Assert.AreEqual(2, queries.Count);
            StringAssert.Contains("Ether", queries[1]);
            StringAssert.DoesNotContain("POTION", queries[1]);
        }

        private sealed class PendingRecipes : HttpMessageHandler
        {
            public int Calls;
            public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Interlocked.Increment(ref Calls);
                Started.TrySetResult();
                await Release.Task.WaitAsync(ct);
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"results":[]}""") };
            }
        }

        [Test]
        public async Task ConcurrentRecipeRequests_ShareWorkAndAllowIndividualCancellation()
        {
            using var cache = new ToolCache();
            var handler = new PendingRecipes();
            using var http = new HttpClient(handler);
            var first = new XIVAPIService(http, NullLogger<XIVAPIService>.Instance, cache);
            var second = new XIVAPIService(http, NullLogger<XIVAPIService>.Instance, cache);
            using var cts = new CancellationTokenSource();
            var initial = first.GetRecipesByItemIdAsync(42);
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var waiting = second.GetRecipesByItemIdAsync(42);
            var cancelled = second.GetRecipesByItemIdAsync(42, cts.Token);
            cts.Cancel();
            handler.Release.TrySetResult();
            Assert.CatchAsync<OperationCanceledException>(() => cancelled);
            await Task.WhenAll(initial, waiting);
            Assert.AreEqual(1, handler.Calls);
        }

        [Test]
        public async Task FailedRecipeLookup_CanBeRetried()
        {
            using var cache = new ToolCache();
            var fail = true;
            var handler = new FakeHttpMessageHandler(_ => fail
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"results":[]}""") });
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance, cache);
            Assert.ThrowsAsync<UpstreamException>(() => service.GetRecipesByItemIdAsync(42));
            fail = false;
            Assert.IsEmpty((await service.GetRecipesByItemIdAsync(42))!);
            Assert.AreEqual(2, handler.CallCount);
        }

        private class SlowHandler : HttpMessageHandler
        {
            private int _inFlight;
            public int MaxInFlight;
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                var now = System.Threading.Interlocked.Increment(ref _inFlight);
                lock (this) MaxInFlight = System.Math.Max(MaxInFlight, now);
                await Task.Delay(30, cancellationToken);
                System.Threading.Interlocked.Decrement(ref _inFlight);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{ "results": [] }""", Encoding.UTF8, "application/json") };
            }
        }

        [Test]
        public async Task GetRecipesByItemIdAsync_LimitsConcurrentRequests()
        {
            var handler = new SlowHandler();
            var service = new XIVAPIService(new HttpClient(handler), NullLogger<XIVAPIService>.Instance);

            var results = await Task.WhenAll(Enumerable.Range(1, 12).Select(id => service.GetRecipesByItemIdAsync(id)));

            Assert.LessOrEqual(handler.MaxInFlight, 4);
            Assert.Greater(handler.MaxInFlight, 1);
            Assert.IsTrue(results.All(r => r != null && !r.Any())); // 沒有配方 = 空集合，不是 null
        }
    
        private static XIVAPIService ChineseService(out FakeHttpMessageHandler handler)
        {
            const string tw = """{"4551":{"tw":"治療藥"},"4552":{"tw":"高級治療劑"},"4553":{"tw":"超級治療藥"},"9":{"tw":"治療藥"},"10":{"tw":""}}""";
            handler = new FakeHttpMessageHandler(req => req.RequestUri!.ToString() == XIVAPIService.TwItemsUrl
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(tw, Encoding.UTF8, "application/json") }
                : throw new AssertionException($"Unexpected request {req.RequestUri}"));
            return new XIVAPIService(new HttpClient(handler), new NullLogger<XIVAPIService>());
        }

        [Test]
        public async Task ResolveItemsAsync_ChineseName_ResolvesLocallyWithoutXivapi()
        {
            var service = ChineseService(out _);

            var result = await service.ResolveItemsAsync(new[] { "高級治療劑", "治療藥", "不存在" });

            Assert.AreEqual(4552, result.Resolved["高級治療劑"].ItemId);
            // 同名的兩個物品：不能亂選，要給候選
            CollectionAssert.AreEquivalent(new[] { 9, 4551 }, result.Unresolved["治療藥"].Select(c => c.ItemId));
            Assert.IsEmpty(result.Unresolved["不存在"]);
        }

        [Test]
        public async Task GetItemIdByNameAsync_ChinesePartial_RanksExactThenPrefix()
        {
            var service = ChineseService(out _);

            var result = (await service.GetItemIdByNameAsync("治療"))!.Select(r => r.Fields.Name).ToList();

            CollectionAssert.AreEqual(new[] { "治療藥", "治療藥", "超級治療藥", "高級治療劑" }.Take(2), result.Take(2));
            CollectionAssert.AreEquivalent(new[] { "治療藥", "治療藥", "高級治療劑", "超級治療藥" }, result);
        }
}
}
