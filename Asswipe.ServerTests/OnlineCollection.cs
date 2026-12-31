using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Asswipe.ServerTests;

/// <summary>All online tests share one server, one test at a time: a process has room for one engine, and the port for one server.</summary>
[CollectionDefinition(Name)]
public sealed class OnlineCollection : ICollectionFixture<OnlineServer>
{
    public const string Name = "Online";
}
