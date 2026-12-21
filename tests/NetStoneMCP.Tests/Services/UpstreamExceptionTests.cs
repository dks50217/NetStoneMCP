using System.Net;
using System.Net.Http;
using NetStoneMCP.Services;
using NUnit.Framework;

namespace NetStoneMCP.Tests.Services;

public class UpstreamExceptionTests
{
    [Test]
    public void Describe_IncludesHttpStatusButNotMessage()
    {
        Assert.AreEqual("HttpRequestException 503",
            UpstreamException.Describe(new HttpRequestException("https://secret.example/?q=x", null, HttpStatusCode.ServiceUnavailable)));
        Assert.AreEqual("HttpRequestException", UpstreamException.Describe(new HttpRequestException("dns failure")));
        Assert.AreEqual("TaskCanceledException", UpstreamException.Describe(new TaskCanceledException()));
    }
}
