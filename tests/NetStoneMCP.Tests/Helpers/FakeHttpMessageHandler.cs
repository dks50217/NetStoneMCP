using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NetStoneMCP.Tests.Helpers
{
    public class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly System.Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public int CallCount { get; private set; }

        public FakeHttpMessageHandler(HttpResponseMessage response) : this(_ => response) { }

        /// <summary>依請求（例如 URL）回傳不同回應</summary>
        public FakeHttpMessageHandler(System.Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_respond(request));
        }
    }
}
