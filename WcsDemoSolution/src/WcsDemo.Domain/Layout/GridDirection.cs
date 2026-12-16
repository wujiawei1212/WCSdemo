namespace WcsDemo.Domain.Layout;

/// <summary>四向联通位掩码。</summary>
[Flags]
public enum GridDirection
{
    /// <summary>四向均不可通行。</summary>
    None = 0,

    /// <summary>向北（排号减小方向）通行。</summary>
    North = 1,

    /// <summary>向东（列号增大方向）通行。</summary>
    East = 2,

    /// <summary>向南（排号增大方向）通行。</summary>
    South = 4,

    /// <summary>向西（列号减小方向）通行。</summary>
    West = 8,
}
