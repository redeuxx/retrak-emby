using System.Net;
using System.Net.Sockets;
using MediaBrowser.Model.Net;
using ReTrak.Api;
using ReTrak.Model;
using Xunit;

namespace ReTrak.Tests;

public class RetryTests
{
    private readonly List<TimeSpan> _delays = [];
    private int _attempts;

    private Task<string> Run(bool repeatable, params Exception[] failures)
        => ReTrakApi.Retry(
            () => _attempts++ < failures.Length ? Task.FromException<string>(failures[_attempts - 1]) : Task.FromResult("ok"),
            repeatable,
            (delay, _) =>
            {
                _delays.Add(delay);
                return Task.CompletedTask;
            },
            CancellationToken.None);

    private static HttpException Status(int code) => new("failed") { StatusCode = (HttpStatusCode)code };

    // The shapes Emby's HTTP client produces
    private static HttpException HostBlocked() => new("Cancelling connection due to a previous timeout.") { IsTimedOut = true };

    private static HttpException NotConnected() => new("refused", new HttpRequestException("refused", new SocketException())) { IsTimedOut = true };

    private static HttpException ResponseLost() => new("lost", new HttpRequestException("lost", new IOException("lost", new SocketException()))) { IsTimedOut = true };

    [Fact]
    public void OnlyTheLatestStartOrPauseOfAUserIsSent()
    {
        var api = new ReTrakApi(null, null, null, null, null);
        var user = new ReTrakUser { LinkedMbUserId = "a" };

        var start = api.GetOutdatedCheck(MediaStatus.Watching, user);
        Assert.False(start());

        var stop = api.GetOutdatedCheck(MediaStatus.Stop, user);
        var next = api.GetOutdatedCheck(MediaStatus.Watching, user);
        api.GetOutdatedCheck(MediaStatus.Watching, new ReTrakUser { LinkedMbUserId = "b" });

        Assert.True(start());
        Assert.False(stop());
        Assert.False(next());
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(422)]
    public async Task RejectedRequestIsNotRetried(int code)
    {
        await Assert.ThrowsAsync<HttpException>(() => Run(true, Status(code)));
        Assert.Equal(1, _attempts);
    }

    [Fact]
    public async Task BlockedHostIsRetriedAfterTheBlockEnds()
    {
        Assert.Equal("ok", await Run(false, NotConnected(), HostBlocked()));
        Assert.All(_delays, delay => Assert.True(delay > TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task PlayIsNotSentTwiceWhenItMayHaveArrived()
    {
        await Assert.ThrowsAsync<HttpException>(() => Run(false, ResponseLost()));
        _attempts = 0;
        await Assert.ThrowsAsync<HttpException>(() => Run(false, Status(500)));
        Assert.Equal(1, _attempts);
    }

    [Fact]
    public async Task RepeatableRequestIsRetriedUpToTheLimit()
    {
        Assert.Equal("ok", await Run(true, ResponseLost(), Status(500)));
        _attempts = 0;
        await Assert.ThrowsAsync<HttpException>(() => Run(true, Status(500), Status(500), Status(500)));
        Assert.Equal(3, _attempts);
    }
}
