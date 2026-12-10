using System;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using Jellyfin.Plugin.SSO_Auth.Auth;
using Xunit;

namespace Jellyfin.Plugin.SSO_Auth.Tests.Auth;

/// <summary>
/// AvatarUrlFormat claim values are attacker-influenced: they are URL-encoded, and only https URLs to
/// public hosts are fetched.
/// </summary>
public class AvatarUrlTests
{
    [Fact]
    public void ClaimValuesAreUrlEncoded()
    {
        var uri = AvatarUrl.Build(
            "https://avatars.example.org/u/@{sub}.png",
            new[] { new Claim("sub", "../../admin?x=1#frag") });

        Assert.NotNull(uri);
        Assert.Equal("avatars.example.org", uri!.Host);
        Assert.Equal("/u/..%2F..%2Fadmin%3Fx%3D1%23frag.png", uri.AbsolutePath);
        Assert.Equal(string.Empty, uri.Query);
        Assert.Equal(string.Empty, uri.Fragment);
    }

    [Fact]
    public void AClaimCannotChooseTheHost()
    {
        var uri = AvatarUrl.Build("https://@{host}/avatar.png", new[] { new Claim("host", "127.0.0.1:8096/x") });

        if (uri is not null)
        {
            Assert.NotEqual("127.0.0.1", uri.Host);
            Assert.Equal(443, uri.Port);
            Assert.Equal("/avatar.png", uri.AbsolutePath);
        }
    }

    [Theory]
    [InlineData("http://avatars.example.org/a.png")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://127.0.0.1/a.png")]
    [InlineData("https://10.1.2.3/a.png")]
    [InlineData("https://192.168.1.10/a.png")]
    [InlineData("https://172.20.0.1/a.png")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://100.64.0.1/a.png")]
    [InlineData("https://[::1]/a.png")]
    [InlineData("https://[fd00::1]/a.png")]
    [InlineData("https://[fe80::1]/a.png")]
    [InlineData("https://[::ffff:127.0.0.1]/a.png")]
    [InlineData("https://localhost/a.png")]
    [InlineData("https://user:pw@avatars.example.org/a.png")]
    [InlineData("not a url")]
    public void NonHttpsAndNonPublicUrlsAreRefused(string format)
    {
        Assert.Null(AvatarUrl.Build(format, Array.Empty<Claim>()));
    }

    [Theory]
    [InlineData("https://avatars.example.org/a.png")]
    [InlineData("https://203.0.113.10/a.png")]
    public void PublicHttpsUrlsAreAccepted(string format)
    {
        Assert.NotNull(AvatarUrl.Build(format, Array.Empty<Claim>()));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.53", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.0.1", false)]
    [InlineData("169.254.1.1", false)]
    [InlineData("100.127.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("64:ff9b::a00:1", false)]
    public void IsPublicClassifiesAddresses(string address, bool expected)
    {
        Assert.Equal(expected, AvatarUrl.IsPublic(IPAddress.Parse(address)));
    }

    [Fact]
    public async Task TheDownloadHandlerRefusesANameThatResolvesToLoopback()
    {
        // The connect step checks the resolved address, so a DNS answer that changed after Build can't
        // reach the server's own network. "localhost" resolves to loopback without any DNS server.
        using var client = new HttpClient(AvatarUrl.CreateHandler());

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetAsync("https://localhost:1/a.png", TestContext.Current.CancellationToken));

        Assert.Contains("non-public", error.ToString(), StringComparison.Ordinal);
    }
}
