namespace WcsDemo.Infrastructure.Identity;

/// <summary>系统内置角色常量。</summary>
public static class AppRoles
{
    /// <summary>系统管理员：拥有用户管理、布局发布、参数配置与全部调度权限。</summary>
    public const string Admin = "Admin";

    /// <summary>操作员：可执行入出库、移库、任务干预与设备控制操作。</summary>
    public const string Operator = "Operator";

    /// <summary>只读观察员：仅允许查看监控画布、库存与任务审计信息。</summary>
    public const string Viewer = "Viewer";

    /// <summary>内置角色全集，用于启动幂等建角与角色合法性校验。</summary>
    public static readonly IReadOnlyList<string> All = [Admin, Operator, Viewer];
}
