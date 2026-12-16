namespace WcsDemo.Domain.Common;

/// <summary>领域实体基类：统一的自增主键。</summary>
public abstract class Entity
{
    /// <summary>数据库自增主键。</summary>
    public long Id { get; protected set; }
}
