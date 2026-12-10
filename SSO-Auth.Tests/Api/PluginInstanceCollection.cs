using Xunit;

namespace Jellyfin.Plugin.SSO_Auth.Tests.Api;

/// <summary>
/// Tests that set the static <c>SSOPlugin.Instance</c> run one at a time, apart from every other test.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PluginInstanceCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "SSOPlugin.Instance";
}
