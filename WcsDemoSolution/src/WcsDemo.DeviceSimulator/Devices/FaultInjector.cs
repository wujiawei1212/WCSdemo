namespace WcsDemo.DeviceSimulator.Devices;

/// <summary>故障注入类型。</summary>
public enum InjectedFault
{
    None,
    Random,
    Scheduled,
}

/// <summary>按任务次数评估是否注入故障；所有设备共享同一实例使「第 N 次任务」为全局计数。</summary>
public sealed class FaultInjector
{
    private readonly Func<double> _nextDouble;
    private volatile FaultInjectionOptions _options;
    private int _taskCount;

    public FaultInjector(FaultInjectionOptions? options = null, Func<double>? nextDouble = null)
    {
        _options = options ?? new FaultInjectionOptions();
        _nextDouble = nextDouble ?? Random.Shared.NextDouble;
    }

    /// <summary>替换配置并重置任务计数；布局热重载时调用。</summary>
    public void Update(FaultInjectionOptions options)
    {
        _options = options;
        Interlocked.Exchange(ref _taskCount, 0);
    }

    /// <summary>登记一次新任务并给出故障决策。</summary>
    public InjectedFault Evaluate()
    {
        var options = _options;
        var taskNumber = Interlocked.Increment(ref _taskCount);
        if (options.FailOnTaskNumber > 0 && taskNumber == options.FailOnTaskNumber)
            return InjectedFault.Scheduled;

        return _nextDouble() < options.RandomFailureRate
            ? InjectedFault.Random
            : InjectedFault.None;
    }
}
