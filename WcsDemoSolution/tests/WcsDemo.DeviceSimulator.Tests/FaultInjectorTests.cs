using WcsDemo.DeviceSimulator;
using WcsDemo.DeviceSimulator.Devices;
using Xunit;

namespace WcsDemo.DeviceSimulator.Tests;

public class FaultInjectorTests
{
    [Fact]
    public void Evaluate_ZeroRate_ReturnsNone()
    {
        var injector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 0 }, () => 0.0);

        Assert.Equal(InjectedFault.None, injector.Evaluate());
    }

    [Fact]
    public void Evaluate_FullRate_ReturnsRandom()
    {
        var injector = new FaultInjector(new FaultInjectionOptions { RandomFailureRate = 1 }, () => 0.0);

        Assert.Equal(InjectedFault.Random, injector.Evaluate());
    }

    [Fact]
    public void Evaluate_ScheduledTaskNumber_FailsOnlyThatTask()
    {
        var injector = new FaultInjector(
            new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 2 },
            () => 1.0);

        Assert.Equal(InjectedFault.None, injector.Evaluate());
        Assert.Equal(InjectedFault.Scheduled, injector.Evaluate());
        Assert.Equal(InjectedFault.None, injector.Evaluate());
    }

    [Fact]
    public void Update_ReplacesOptionsAndResetsCounter()
    {
        var injector = new FaultInjector(
            new FaultInjectionOptions { RandomFailureRate = 0 },
            () => 1.0);

        Assert.Equal(InjectedFault.None, injector.Evaluate());
        injector.Update(new FaultInjectionOptions { RandomFailureRate = 0, FailOnTaskNumber = 1 });

        Assert.Equal(InjectedFault.Scheduled, injector.Evaluate());
    }
}
