using PathDial.Core;

namespace PathDial.Tests;

public sealed class SessionTests
{
    [Fact]
    public async Task SwitchConfirmsAndResetsExistingConnections()
    {
        var platform = new Platform();
        await using var session = new Session(platform);
        await session.StartAsync(new() { Node = "a" }, default);
        await session.SelectAsync("b", default);
        Assert.Equal(new[] { ("a", false), ("b", true) }, platform.Kernel.Selections);
        Assert.Equal("b", session.Selected);
        await session.StopAsync(default);
        Assert.Equal(("REJECT", true), platform.Kernel.Selections.Last());
        Assert.True(platform.Engine.Closed);
        Assert.True(platform.Ownership.Closed);
    }

    [Fact]
    public async Task LinkDropBlocksAndDoesNotRecoverUntilRequested()
    {
        var platform = new Platform();
        await using var session = new Session(platform);
        var config = new Settings { Egress = "test", Node = "b" };
        await session.StartAsync(config, default);
        platform.Online = false;
        await session.TickAsync(config, default);
        Assert.Equal(SessionState.Blocked, session.State);
        Assert.Equal(("REJECT", true), platform.Kernel.Selections.Last());
        await Assert.ThrowsAsync<PathDialException>(() => session.RecoverAsync(default));
        platform.Online = true;
        await session.TickAsync(config, default);
        Assert.Equal(SessionState.Blocked, session.State);
        await session.RecoverAsync(default);
        Assert.Equal(SessionState.Connected, session.State);
        Assert.Equal(("b", true), platform.Kernel.Selections.Last());
    }

    [Fact]
    public async Task ActivationFailureReleasesOwnershipAndRejectsTraffic()
    {
        var platform = new Platform { FailStart = true };
        await using var session = new Session(platform);
        await Assert.ThrowsAsync<PathDialException>(() => session.StartAsync(new(), default));
        Assert.True(platform.Ownership.Closed);
        Assert.Equal(SessionState.Faulted, session.State);
        Assert.Equal(("REJECT", true), platform.Kernel.Selections.Last());
    }

    [Fact]
    public async Task UpdatingAppsPassesOnlySelectedEntries()
    {
        var platform = new Platform();
        await using var session = new Session(platform);
        await session.StartAsync(new(), default);
        var one = new AppProfile("One", "one");
        var other = new AppProfile("Other", "other", Selected: false);
        await session.UpdateAppsAsync(new() { Apps = [one, other] }, default);
        Assert.Equal(one, Assert.Single(platform.Engine.Apps));
    }

    [Fact]
    public async Task FailedSubscriptionRefreshKeepsCurrentNodes()
    {
        var platform = new Platform();
        await using var session = new Session(platform);
        await session.LoadAsync(new() { Node = "b" }, default);
        var generation = session.Generation;
        platform.FailLoad = true;
        await Assert.ThrowsAsync<PathDialException>(() => session.LoadAsync(new(), default));
        Assert.Equal(generation, session.Generation);
        Assert.Equal("b", session.Selected);
        Assert.Equal(2, session.Nodes.Count);
    }

    private sealed class Platform : ISessionPlatform
    {
        public Kernel Kernel { get; } = new();
        public Engine Engine { get; } = new();
        public Lease Ownership { get; } = new();
        public bool Online { get; set; } = true;
        public bool FailStart { get; init; }
        public bool FailLoad { get; set; }
        public bool IsOnline(string adapter) => Online;
        public ValueTask<IAsyncDisposable> AcquireAsync(string mode, CancellationToken cancellation) =>
            ValueTask.FromResult<IAsyncDisposable>(Ownership);
        public Task<IKernel> LoadAsync(Settings settings, CancellationToken cancellation, bool refresh = false) => FailLoad
            ? throw new PathDialException("test") : Task.FromResult<IKernel>(Kernel);
        public Task<ITakeover> StartAsync(Settings settings, IKernel kernel, CancellationToken cancellation) => FailStart
            ? throw new PathDialException("test") : Task.FromResult<ITakeover>(Engine);
    }

    private sealed class Lease : IAsyncDisposable
    {
        public bool Closed { get; private set; }
        public ValueTask DisposeAsync() { Closed = true; return ValueTask.CompletedTask; }
    }

    private sealed class Engine : ITakeover
    {
        public bool Closed { get; private set; }
        public IReadOnlyList<AppProfile> Apps { get; private set; } = [];
        public Task<EngineStatus> UpdateAsync(IReadOnlyList<AppProfile> apps, CancellationToken cancellation)
        {
            Apps = apps;
            return Task.FromResult(new EngineStatus(new Dictionary<string, int>()));
        }
        public ValueTask DisposeAsync() { Closed = true; return ValueTask.CompletedTask; }
    }

    private sealed class Kernel : IKernel
    {
        public IReadOnlyList<Node> Nodes { get; } = [new("a", "TCP"), new("b", "TCP")];
        public bool Alive { get; private set; } = true;
        public List<(string, bool)> Selections { get; } = [];
        public Task SelectAsync(string node, bool resetConnections, CancellationToken cancellation)
        {
            Selections.Add((node, resetConnections));
            return Task.CompletedTask;
        }
        public Task<Traffic> TrafficAsync(CancellationToken cancellation) => Task.FromResult(new Traffic());
        public Task<int?> ProbeAsync(Node node, CancellationToken cancellation) => Task.FromResult<int?>(50);
        public ValueTask DisposeAsync() { Alive = false; return ValueTask.CompletedTask; }
    }
}
