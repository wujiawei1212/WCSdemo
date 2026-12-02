namespace WcsDemo.Wcs.Routing;

/// <summary>提升机任务类型：空箱升降、载车升降、载货升降（预留）。</summary>
public enum LiftTaskKind
{
    /// <summary>空箱升降：轿厢无车无货且空闲时移动至目标层接驳。</summary>
    EmptyMove,

    /// <summary>载车升降：目标穿梭车已进入轿厢且双方空闲时随梯跨层。</summary>
    CarryShuttle,

    /// <summary>载货升降（预留）：提升机独立载货（轿厢无穿梭车）且空闲时跨层。</summary>
    CarryCargo,
}
