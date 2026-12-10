#nullable disable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Jellyfin.Plugin.SSO_Auth.Api;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Jellyfin.Plugin.SSO_Auth.Tests.Api;

/// <summary>
/// Linking runs only as a server-side transaction (StartLink, then the provider's callback). The old
/// route that linked whatever completed sign-in the client posted skipped that transaction.
/// </summary>
public class LinkRouteTests
{
    private static IEnumerable<(string Method, string Template, string Action)> Routes()
    {
        return typeof(SSOController)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .SelectMany(action => action.GetCustomAttributes<HttpMethodAttribute>()
                .SelectMany(attribute => attribute.HttpMethods.Select(method => (method, attribute.Template, action.Name))));
    }

    [Fact]
    public void LegacyPostLinkRouteIsGone()
    {
        Assert.DoesNotContain(
            Routes(),
            route => string.Equals(route.Method, "POST", StringComparison.OrdinalIgnoreCase)
                && string.Equals(route.Template, "{mode}/Link/{provider}/{jellyfinUserId}", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void LegacyLinkHelpersAreGone()
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Assert.Null(typeof(SSOController).GetMethod("AddCanonicalLink", All));
        Assert.Null(typeof(SSOController).GetMethod("SamlLink", All));
        Assert.Null(typeof(SSOController).GetMethod("OidLink", All));
    }

    [Theory]
    [InlineData("POST", "OID/StartLink/{provider}")]
    [InlineData("POST", "SAML/StartLink/{provider}")]
    [InlineData("DELETE", "{mode}/Link/{provider}/{jellyfinUserId}/{canonicalName}")]
    public void LinkingTransactionAndUnlinkRoutesRemain(string method, string template)
    {
        Assert.Contains(
            Routes(),
            route => string.Equals(route.Method, method, StringComparison.OrdinalIgnoreCase)
                && string.Equals(route.Template, template, StringComparison.Ordinal));
    }
}
