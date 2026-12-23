using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Tests;

[TestClass]
public sealed class HostConnectionTests
{
    private readonly FakeClock clock = new();
    private readonly FakeLog log = new();
    private readonly List<FakeSession> sessions = [];

    [TestMethod]
    public async Task ProcessStartsOnlyOnDemandAndIsReused()
    {
        FakeLauncher launcher = Healthy();
        await using HostConnection connection = Create(launcher);
        Assert.AreEqual(0, launcher.Launches);

        await connection.ConnectAsync("/a", CancellationToken.None);
        InitializeResult result = await connection.ConnectAsync("/a", CancellationToken.None);

        Assert.AreEqual(1, launcher.Launches);
        Assert.AreEqual("1.0.0", result.HostVersion);
    }

    [TestMethod]
    public async Task AnotherFolderReplacesTheProcess()
    {
        FakeLauncher launcher = Healthy();
        await using HostConnection connection = Create(launcher);
        await connection.ConnectAsync("/a", CancellationToken.None);

        await connection.ConnectAsync("/b", CancellationToken.None);

        Assert.AreEqual(2, launcher.Launches);
        Assert.IsTrue(sessions[0].Disposed);
        Assert.IsFalse(sessions[1].Disposed);
    }

    /// <summary>Only a crash uses the limit of restarts, and a good start ends the repair.</summary>
    [TestMethod]
    public async Task ChangesOfTheFolderHaveNoLimit()
    {
        await using HostConnection connection = Create(Healthy());

        for (int change = 0; change < RestartBudget.Limit + 3; change++)
        {
            await connection.ConnectAsync("/" + change, CancellationToken.None);
        }

        Assert.IsTrue(sessions[^1].IsAlive);
    }

    [TestMethod]
    public async Task CrashIsRepairedThreeTimesAndThenStops()
    {
        FakeLauncher launcher = Healthy();
        await using HostConnection connection = Create(launcher);
        await connection.ConnectAsync("/a", CancellationToken.None);
        for (int restart = 0; restart < RestartBudget.Limit; restart++)
        {
            sessions[^1].IsAlive = false;
            await connection.ConnectAsync("/a", CancellationToken.None);
        }

        sessions[^1].IsAlive = false;

        await AssertUnavailableAsync(connection, HostFailure.RestartLimitReached);
        await AssertUnavailableAsync(connection, HostFailure.RestartLimitReached);
        Assert.AreEqual(1 + RestartBudget.Limit, launcher.Launches);
    }

    /// <summary>The start after a stop is a normal one, so it works also when no repair is left.</summary>
    [TestMethod]
    public async Task AStopEndsTheRepair()
    {
        using CancellationTokenSource source = new();
        bool isBroken = false;
        FakeLauncher healthy = Healthy();
        FakeLauncher launcher = new((_, token) =>
        {
            if (!isBroken)
            {
                return healthy.LaunchAsync(token);
            }

            source.Cancel();
            return Task.FromException<IHostSession>(new HostStartException("broken"));
        });
        await using HostConnection connection = Create(launcher);
        await connection.ConnectAsync("/a", CancellationToken.None);
        for (int restart = 1; restart < RestartBudget.Limit; restart++)
        {
            sessions[^1].IsAlive = false;
            await connection.ConnectAsync("/a", CancellationToken.None);
        }

        // The last repair is used by a start that fails and that the user cancels.
        (sessions[^1].IsAlive, isBroken) = (false, true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => connection.ConnectAsync("/a", source.Token));
        isBroken = false;
        await connection.StopAsync();

        Assert.AreEqual("1.0.0", (await connection.ConnectAsync("/a", CancellationToken.None)).HostVersion);
    }

    [TestMethod]
    public void ARestartIsForgottenAtTheEndOfTheWindow()
    {
        RestartBudget budget = new(clock);
        Assert.IsTrue(Enumerable.Range(0, RestartBudget.Limit).All(_ => budget.TryTake()));
        Assert.IsFalse(budget.TryTake());

        clock.Now += RestartBudget.Window;

        Assert.IsTrue(budget.TryTake());
    }

    [TestMethod]
    public async Task ACancelledStartIsNotRepeated()
    {
        using CancellationTokenSource source = new();
        FakeLauncher launcher = new((_, _) =>
        {
            source.Cancel();
            return Task.FromException<IHostSession>(new HostStartException("broken"));
        });
        await using HostConnection connection = Create(launcher);

        await Assert.ThrowsAsync<OperationCanceledException>(() => connection.ConnectAsync("/a", source.Token));

        Assert.AreEqual(1, launcher.Launches);
    }

    [TestMethod]
    public async Task OldCrashesDoNotCount()
    {
        FakeLauncher launcher = Healthy();
        await using HostConnection connection = Create(launcher);
        await connection.ConnectAsync("/a", CancellationToken.None);

        for (int restart = 0; restart < 10; restart++)
        {
            clock.Now += TimeSpan.FromMinutes(2);
            sessions[^1].IsAlive = false;
            await connection.ConnectAsync("/a", CancellationToken.None);
        }

        Assert.AreEqual(11, launcher.Launches);
    }

    [TestMethod]
    public async Task ManualRestartClearsTheLimit()
    {
        bool broken = true;
        FakeLauncher launcher = new((_, _) => broken
            ? Task.FromException<IHostSession>(new HostStartException("broken"))
            : Task.FromResult<IHostSession>(new FakeSession()));
        await using HostConnection connection = Create(launcher);
        await AssertUnavailableAsync(connection, HostFailure.RestartLimitReached);
        Assert.AreEqual(1 + RestartBudget.Limit, launcher.Launches);
        broken = false;
        clock.Now += TimeSpan.FromHours(1);
        await AssertUnavailableAsync(connection, HostFailure.RestartLimitReached);

        InitializeResult result = await connection.RestartAsync("/a", CancellationToken.None);

        Assert.AreEqual("1.0.0", result.HostVersion);
    }

    [TestMethod]
    public async Task ARestartByHandDoesNotUseTheLimit()
    {
        FakeLauncher healthy = Healthy();
        await using HostConnection connection = Create(new FakeLauncher((_, token) => healthy.LaunchAsync(token)));
        await connection.ConnectAsync("/a", CancellationToken.None);
        for (int restart = 0; restart < RestartBudget.Limit; restart++)
        {
            sessions[^1].IsAlive = false;
            await connection.ConnectAsync("/a", CancellationToken.None);
        }

        sessions[^1].IsAlive = false;
        await AssertUnavailableAsync(connection, HostFailure.RestartLimitReached);
        await connection.RestartAsync("/a", CancellationToken.None);
        for (int restart = 0; restart < RestartBudget.Limit; restart++)
        {
            sessions[^1].IsAlive = false;
            await connection.ConnectAsync("/a", CancellationToken.None);
        }
    }

    [TestMethod]
    public async Task StopEndsTheProcessAndAllowsAnotherStart()
    {
        FakeLauncher launcher = Healthy();
        await using HostConnection connection = Create(launcher);
        await connection.StopAsync();
        await connection.ConnectAsync("/a", CancellationToken.None);

        await connection.StopAsync();
        Assert.IsTrue(sessions[0].Disposed);

        await connection.ConnectAsync("/a", CancellationToken.None);
        Assert.AreEqual(2, launcher.Launches);
    }

    [TestMethod]
    public async Task IncompatibleAnswerEndsTheProcessWithoutRetry()
    {
        FakeSession session = new() { ProtocolVersion = ProtocolInfo.Version + ".1" };
        FakeLauncher launcher = new((_, _) => Task.FromResult<IHostSession>(session));
        await using HostConnection connection = Create(launcher);

        await AssertUnavailableAsync(connection, HostFailure.IncompatibleProtocol);

        Assert.IsTrue(session.Disposed);
        Assert.AreEqual(1, launcher.Launches);
    }

    [TestMethod]
    public async Task FailureDuringInitializeIsRetried()
    {
        FakeSession broken = new() { Failure = new HostStartException("ended") };
        FakeLauncher launcher = new((launch, _) => Task.FromResult<IHostSession>(launch == 1 ? broken : new FakeSession()));
        await using HostConnection connection = Create(launcher);

        await connection.ConnectAsync("/a", CancellationToken.None);

        Assert.IsTrue(broken.Disposed);
        Assert.AreEqual(2, launcher.Launches);
    }

    [TestMethod]
    public async Task CancellationStopsTheStartAndKeepsTheConnectionUsable()
    {
        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeLauncher launcher = new(async (launch, token) =>
        {
            if (launch == 1)
            {
                waiting.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            }

            return new FakeSession();
        });
        await using HostConnection connection = Create(launcher);
        using CancellationTokenSource source = new();
        Task<InitializeResult> first = connection.ConnectAsync("/a", source.Token);
        await waiting.Task;

        await source.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => first);
        await connection.ConnectAsync("/a", CancellationToken.None);
        Assert.AreEqual(2, launcher.Launches);
    }

    [TestMethod]
    public async Task DisposeCancelsAStartInProgress()
    {
        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeLauncher launcher = new(async (_, token) =>
        {
            waiting.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return new FakeSession();
        });
        HostConnection connection = Create(launcher);
        Task<InitializeResult> start = connection.ConnectAsync("/a", CancellationToken.None);
        await waiting.Task;

        await connection.DisposeAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => start);
    }

    private static async Task AssertUnavailableAsync(HostConnection connection, HostFailure failure)
    {
        HostUnavailableException exception = await Assert.ThrowsExactlyAsync<HostUnavailableException>(
            () => connection.ConnectAsync("/a", CancellationToken.None));
        Assert.AreEqual(failure, exception.Failure);
    }

    [TestMethod]
    public async Task ProjectsAreEvaluatedOnlyWhileTheUserTrustsThem()
    {
        string trust = string.Empty;
        await using HostConnection connection = new(
            Healthy(), new RestartBudget(clock), new OpenDocuments(), log, _ => Task.FromResult(trust));
        await connection.ConnectAsync("/a", CancellationToken.None);
        trust = "/a";
        await connection.ConnectAsync("/a", CancellationToken.None);
        await connection.ConnectAsync("/a", CancellationToken.None);
        trust = string.Empty;
        await connection.ConnectAsync("/a", CancellationToken.None);

        CollectionAssert.AreEqual(new[] { string.Empty, "/a", string.Empty }, sessions.ConvertAll(session => session.TrustedFolders));
        CollectionAssert.AreEqual(new[] { true, true, false }, sessions.ConvertAll(session => session.Disposed));
    }

    [TestMethod]
    public async Task OptionsThatCannotBeReadMeanNoTrust()
    {
        await using HostConnection connection = new(
            Healthy(), new RestartBudget(clock), new OpenDocuments(), log, _ => throw new InvalidOperationException("private text"));

        await connection.ConnectAsync("/a", CancellationToken.None);

        Assert.AreEqual(string.Empty, sessions[0].TrustedFolders);
        Assert.Contains(line => line.Contains("InvalidOperationException", StringComparison.Ordinal), log.Messages);
        Assert.DoesNotContain(line => line.Contains("private text", StringComparison.Ordinal), log.Messages);
    }

    private HostConnection Create(IHostLauncher launcher) => new(launcher, new RestartBudget(clock), new OpenDocuments(), log);

    private FakeLauncher Healthy() => new((_, _) =>
    {
        FakeSession session = new();
        sessions.Add(session);
        return Task.FromResult<IHostSession>(session);
    });
}
