using Microsoft.VisualStudio.TestTools.UnitTesting;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.Tests;

[TestClass]
public sealed class MacroTimelineTests
{
    [TestMethod]
    public void TimelineRejectsTooManyStepsAndTooLongExpandedDuration()
    {
        var tooMany = Enumerable.Range(0, 257).Select(_ => MacroStep.Wait(TimeSpan.FromMilliseconds(1)));
        Assert.ThrowsExactly<InvalidDataException>(() => new MacroTimeline("TooMany", tooMany, 1));

        var tooLong = new[] { MacroStep.Wait(TimeSpan.FromSeconds(31)) };
        Assert.ThrowsExactly<InvalidDataException>(() => new MacroTimeline("TooLong", tooLong, 2));
    }

    [TestMethod]
    public void SchedulerEmitsTimedButtonDownAndUp()
    {
        var timeline = new MacroTimeline("Jump", [
            MacroStep.ButtonDown(new OutputAction(OutputKind.VirtualButton, ControllerButtons.South)),
            MacroStep.Wait(TimeSpan.FromMilliseconds(20)),
            MacroStep.ButtonUp(new OutputAction(OutputKind.VirtualButton, ControllerButtons.South))
        ], 1);
        var scheduler = new MacroScheduler();

        scheduler.Start(timeline, TimeSpan.Zero);

        Assert.AreEqual(ControllerButtons.South, scheduler.Tick(TimeSpan.Zero).Single().Button);
        Assert.IsEmpty(scheduler.Tick(TimeSpan.FromMilliseconds(10)));
        Assert.AreEqual(ControllerButtons.South, scheduler.Tick(TimeSpan.FromMilliseconds(20)).Single().Button);
        Assert.IsEmpty(scheduler.ActiveOutputs);
    }

    [TestMethod]
    public void CancelAllReleasesOwnedOutputs()
    {
        var action = new OutputAction(OutputKind.VirtualButton, ControllerButtons.North);
        var scheduler = new MacroScheduler();
        scheduler.Start(new MacroTimeline("Hold", [MacroStep.ButtonDown(action), MacroStep.Wait(TimeSpan.FromSeconds(10))], 1), TimeSpan.Zero);
        scheduler.Tick(TimeSpan.Zero);

        var releases = scheduler.CancelAll();

        Assert.AreEqual(action, releases.Single());
        Assert.IsEmpty(scheduler.ActiveOutputs);
    }
}
