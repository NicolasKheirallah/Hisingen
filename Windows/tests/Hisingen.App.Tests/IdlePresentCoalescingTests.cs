using System.Reflection;
using Hisingen.App.Views;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hisingen.App.Tests;

/// <summary>
/// Agent 130: a refresh cycle used to present six times (the first paint plus one per
/// enrich completion), and each deferred drain rebuilt the Plan page once per Apply*
/// call in the drain. Both multiplied work that draws the same shared state, so the
/// coalescing decisions are pinned here: the first request queues the run, later
/// requests before that run starts collapse into it, and a request made while the run
/// executes queues a fresh run so no update is stranded.
/// </summary>
[TestClass]
public sealed class IdlePresentCoalescingTests
{
    [TestMethod]
    public void FirstRequestQueuesAndLaterRequestsCoalesceUntilTaken()
    {
        var gate = new CoalescedGate();

        Assert.IsFalse(gate.IsPending);
        Assert.IsTrue(gate.Request(), "The first request queues the runner.");
        Assert.IsTrue(gate.IsPending);
        Assert.IsFalse(gate.Request(),
            "A second request while queued must not queue a duplicate run.");
        Assert.IsFalse(gate.Request());

        Assert.IsTrue(gate.TakePending(), "The queued runner takes its pending request.");
        Assert.IsFalse(gate.IsPending);
        Assert.IsFalse(gate.TakePending(), "Nothing remains pending after the take.");
        Assert.IsTrue(gate.Request(), "After the take, the next request queues again.");
    }

    [TestMethod]
    public void RequestDuringRunQueuesTheNextRun()
    {
        var gate = new CoalescedGate();
        Assert.IsTrue(gate.Request());

        // The runner takes the gate before it draws, exactly as the coalesced present
        // and the Plan refresh runners do, so state changed during the run re-queues.
        Assert.IsTrue(gate.TakePending());
        Assert.IsTrue(gate.Request(), "A request made while the run executes queues again.");
        Assert.IsTrue(gate.TakePending());
        Assert.IsFalse(gate.IsPending);
    }

    [TestMethod]
    public void ConcurrentRequestsQueueExactlyOneRun()
    {
        var gate = new CoalescedGate();
        var wins = 0;

        Parallel.For(0, 64, _ =>
        {
            if (gate.Request())
            {
                Interlocked.Increment(ref wins);
            }
        });

        Assert.AreEqual(1, wins,
            "Enrich completions arrive on thread-pool threads; only one may queue the present.");
        Assert.IsTrue(gate.TakePending());
    }

    [TestMethod]
    public void PlanPageHoldsACoalescingGateForItsRefresh()
    {
        var field = typeof(PlanPage).GetField(
            "refreshGate", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.IsNotNull(field, "PlanPage must coalesce its full refresh through one gate.");
        Assert.AreEqual(typeof(CoalescedGate), field!.FieldType);
    }

    [TestMethod]
    public void EnrichPresentsGoThroughTheCoalescingRequest()
    {
        var source = AppSource("App.Refresh.cs");

        StringAssert.Contains(source, "var presentGate = new CoalescedGate();");
        StringAssert.Contains(source, "void RequestPresent()");
        Assert.IsFalse(source.Contains("Enqueue(PresentCurrent)", StringComparison.Ordinal),
            "An enrich completion must not present directly; it coalesces through RequestPresent.");
    }

    [TestMethod]
    public void PlanRefreshCoalescesAndFlushesOnLoad()
    {
        var source = AppSource("Views/PlanPage.xaml.cs");

        StringAssert.Contains(source, "Loaded += (_, _) => FlushQueuedRefresh();");
        StringAssert.Contains(source, "private void RefreshNow()");
        StringAssert.Contains(source, "queue.TryEnqueue(RunQueuedRefresh)",
            "A visible Plan page queues one refresh run instead of rebuilding per apply.");
    }

    private static string AppSource(string relativePath) =>
        File.ReadAllText(Path.Combine(
            RepositoryRoot(), "Windows", "src", "Hisingen.App",
            relativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static string RepositoryRoot()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("HISINGEN_REPO_ROOT"),
            AppContext.BaseDirectory
        };
        foreach (var start in roots)
        {
            var directory = start is null ? null : new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(
                        directory.FullName, "Windows", "src", "Hisingen.App")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
