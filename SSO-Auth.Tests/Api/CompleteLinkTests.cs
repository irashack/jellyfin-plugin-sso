using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.SSO_Auth.Api;
using Jellyfin.Plugin.SSO_Auth.Config;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Cryptography;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Jellyfin.Plugin.SSO_Auth.Tests.Api;

/// <summary>
/// The provider's callback no longer writes a link; CompleteLink writes it only for the Jellyfin user
/// who started the linking transaction (another browser holding the provider URL can't).
/// </summary>
[Collection(PluginInstanceCollection.Name)]
public sealed class CompleteLinkTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sso-auth-complete-link-" + Guid.NewGuid().ToString("N"));
    private readonly IAuthorizationContext _authContext = Substitute.For<IAuthorizationContext>();
    private readonly SSOPlugin _plugin;

    public CompleteLinkTests()
    {
        Directory.CreateDirectory(_directory);
        var applicationPaths = Substitute.For<IApplicationPaths>();
        applicationPaths.PluginsPath.Returns(_directory);
        applicationPaths.PluginConfigurationsPath.Returns(_directory);
        var serializer = Substitute.For<IXmlSerializer>();
        serializer.DeserializeFromFile(Arg.Any<Type>(), Arg.Any<string>()).Returns(new PluginConfiguration());
        _plugin = new SSOPlugin(applicationPaths, serializer);
        _plugin.Configuration.OidConfigs["pid"] = new OidConfig();
    }

    [Fact]
    public async Task AnotherSignedInUserCannotCompleteTheLink_AndNothingIsLinked()
    {
        var starter = TestModel.NewUser("attacker");
        var victim = TestModel.NewUser("victim");
        string token = SSOController.PendingLinks.Add("oid", "pid", starter.Id, "victim-sub")!;

        var result = await ControllerFor(victim).CompleteLink("oid", "pid", new LinkCompletionRequest { Data = token });

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Empty(_plugin.Configuration.OidConfigs["pid"].CanonicalLinks);

        // The token was spent by the refused attempt.
        var retry = await ControllerFor(starter).CompleteLink("oid", "pid", new LinkCompletionRequest { Data = token });
        Assert.IsType<BadRequestObjectResult>(retry);
        Assert.Empty(_plugin.Configuration.OidConfigs["pid"].CanonicalLinks);
    }

    [Fact]
    public async Task TheStarterCompletesTheLink()
    {
        var starter = TestModel.NewUser("alice");
        string token = SSOController.PendingLinks.Add("oid", "pid", starter.Id, "alice-sub")!;

        var result = await ControllerFor(starter).CompleteLink("oid", "pid", new LinkCompletionRequest { Data = token });

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(starter.Id, _plugin.Configuration.OidConfigs["pid"].CanonicalLinks["alice-sub"]);
    }

    [Fact]
    public async Task AnUnauthenticatedRequestCannotCompleteTheLink()
    {
        var starter = TestModel.NewUser("alice");
        string token = SSOController.PendingLinks.Add("oid", "pid", starter.Id, "alice-sub")!;
        _authContext.GetAuthorizationInfo(Arg.Any<HttpRequest>()).Returns(new AuthorizationInfo { IsAuthenticated = false });

        var result = await NewController().CompleteLink("oid", "pid", new LinkCompletionRequest { Data = token });

        Assert.IsType<UnauthorizedResult>(result);
        Assert.Empty(_plugin.Configuration.OidConfigs["pid"].CanonicalLinks);
    }

    public void Dispose()
    {
        typeof(SSOPlugin)
            .GetProperty(nameof(SSOPlugin.Instance), BindingFlags.Public | BindingFlags.Static)!
            .SetValue(null, null);
        Directory.Delete(_directory, recursive: true);
    }

    private SSOController ControllerFor(User user)
    {
        _authContext.GetAuthorizationInfo(Arg.Any<HttpRequest>()).Returns(new AuthorizationInfo
        {
            IsAuthenticated = true,
            User = user,
            UserId = user.Id,
        });
        return NewController();
    }

    private SSOController NewController()
    {
        return new SSOController(
            NullLogger<SSOController>.Instance,
            NullLoggerFactory.Instance,
            Substitute.For<ISessionManager>(),
            Substitute.For<IUserManager>(),
            _authContext,
            Substitute.For<ICryptoProvider>(),
            Substitute.For<IProviderManager>(),
            Substitute.For<System.Net.Http.IHttpClientFactory>(),
            Substitute.For<IServerConfigurationManager>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }
}
