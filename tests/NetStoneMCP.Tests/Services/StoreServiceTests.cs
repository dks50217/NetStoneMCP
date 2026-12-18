using System;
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
    public class StoreServiceTests
    {
        [Test]
        public async Task Products_ReuseOnlyMatchingFilterCategoryAndLimit()
        {
            using var cache = new ToolCache();
            var handler = new FakeHttpMessageHandler(req => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(req.RequestUri!.AbsolutePath.EndsWith("/categories")
                    ? """{"categories":[{"id":1,"name":"Mounts"},{"id":2,"name":"Minions"}]}"""
                    : """{"products":[]}""")
            });
            using var http = new HttpClient(handler);
            var service = new StoreService(http, NullLogger<StoreService>.Instance, cache);
            for (var i = 0; i < 2; i++)
            {
                await service.GetStoreNewItem();
                await service.GetStoreNewItem(10);
                await service.GetStoreOnSaleItem();
                await service.GetStoreProduct("Mounts");
                await service.GetStoreProduct("Minions");
                Assert.AreEqual(6, handler.CallCount);
            }
        }

        [Test]
        public async Task GetStoreCategories_ReturnsList()
        {
            var dto = new StoreDto
            {
                categories = new List<StoreCategory>
                {
                    new StoreCategory{ id = 1, name = "Cat" }
                }
            };
            var json = JsonSerializer.Serialize(dto);
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
            var client = new HttpClient(handler);
            var logger = new NullLogger<StoreService>();
            var service = new StoreService(client, logger);

            var result = await service.GetStoreCategories();

            Assert.IsNotNull(result);
            Assert.AreEqual(1, result!.Count());
        }

        [Test]
        public async Task GetStoreCategories_WithCache_UsesCacheOnSecondCall()
        {
            var dto = new StoreDto
            {
                categories = new List<StoreCategory>
                {
                    new StoreCategory{ id = 1, name = "Mounts" }
                }
            };
            var json = JsonSerializer.Serialize(dto);
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
            var client = new HttpClient(handler);
            var logger = new NullLogger<StoreService>();
            using var cache = new ToolCache();
            var service = new StoreService(client, logger, cache);

            var result1 = await service.GetStoreCategories();
            var result2 = await service.GetStoreCategories();

            Assert.IsNotNull(result1);
            Assert.IsNotNull(result2);
            Assert.AreEqual(1, handler.CallCount, "Should use memory cache and avoid second HTTP request");
        }

        [Test]
        public async Task GetStoreProduct_WhenCategoryNotFound_ReturnsNullWithoutCallingProductEndpoint()
        {
            var dto = new StoreDto
            {
                categories = new List<StoreCategory>
                {
                    new StoreCategory{ id = 1, name = "Costumes" }
                }
            };
            var json = JsonSerializer.Serialize(dto);
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
            var client = new HttpClient(handler);
            var logger = new NullLogger<StoreService>();
            var service = new StoreService(client, logger);

            var result = await service.GetStoreProduct("NonExistentCategory");

            Assert.IsNull(result);
            Assert.AreEqual(1, handler.CallCount, "Should only have called categories endpoint");
        }

        [Test]
        public async Task GetStoreProduct_FiltersByCategoryId()
        {
            // 以前送 categoryID（大寫 D），API 不認得就忽略，任何分類都回傳同一份新品清單
            var urls = new List<string>();
            var handler = new FakeHttpMessageHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                urls.Add(url);
                var body = url.Contains("/categories")
                    ? JsonSerializer.Serialize(new StoreDto { categories = new List<StoreCategory> { new() { id = 1, name = "Costume Set" }, new() { id = 11, name = "Mounts" } } })
                    : """{"products":[]}""";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            });
            var service = new StoreService(new HttpClient(handler), new NullLogger<StoreService>());

            await service.GetStoreProduct("mounts");

            var productUrl = urls.Single(u => u.Contains("/products/"));
            StringAssert.Contains("&categoryId=11", productUrl);
        }

        [Test]
        public async Task GetStoreNewItem_PassesLimit_AndReportsHasMore()
        {
            string? url = null;
            var handler = new FakeHttpMessageHandler(req =>
            {
                url = req.RequestUri!.ToString();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"status":0,"products":[{"name":"A","priceText":"$1","thumbnailUrl":"x"}],"meta":{"count":1,"nextOffset":1}}""", Encoding.UTF8, "application/json")
                };
            });
            var service = new StoreService(new HttpClient(handler), new NullLogger<StoreService>());

            var result = await service.GetStoreNewItem(limit: 20);

            StringAssert.Contains("limit=20", url);
            Assert.IsTrue(result!.hasMore);
            var json = JsonSerializer.Serialize(result);
            StringAssert.DoesNotContain("thumbnail", json.ToLowerInvariant());
            StringAssert.DoesNotContain("meta", json);
        }

        [Test]
        public void GetStoreNewItem_OnHttpError_ThrowsUpstreamException()
        {
            var handler = new FakeHttpMessageHandler(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            var client = new HttpClient(handler);
            var logger = new NullLogger<StoreService>();
            var service = new StoreService(client, logger);

            Assert.ThrowsAsync<UpstreamException>(() => service.GetStoreNewItem());
        }
    }
}
