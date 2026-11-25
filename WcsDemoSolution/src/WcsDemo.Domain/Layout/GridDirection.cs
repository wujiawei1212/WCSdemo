namespace WcsDemo.Domain.Layout;

/// <summary>四向联通掩码。</summary>
[Flags]
public enum GridDirection
{
    None = 0,
    North = 1,
    East = 2,
    South = 4,
    West = 8,
}
