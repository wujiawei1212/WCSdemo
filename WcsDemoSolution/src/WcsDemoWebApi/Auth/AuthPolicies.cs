using Microsoft.AspNetCore.Authorization;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemoWebApi.Auth;

/// <summary>系统 RBAC 授权策略定义。</summary>
public static class AuthPolicies
{
    /// <summary>只读观察者及以上权限（Admin / Operator / Viewer）：用于查询视图与订阅监控大屏。</summary>
    public const string ViewerOrAbove = "ViewerOrAbove";

    /// <summary>操作员及以上权限（Admin / Operator）：用于单据作业、任务重发与设备/库位人工干预。</summary>
    public const string OperatorOrAbove = "OperatorOrAbove";

    /// <summary>仅限系统管理员（Admin）：用于用户与角色管理、布局发布/回滚及系统参数配置。</summary>
    public const string AdminOnly = "AdminOnly";

    /// <summary>向 ASP.NET Core 授权系统注册三级 RBAC 角色策略。</summary>
    public static void Configure(AuthorizationOptions options)
    {
        options.AddPolicy(ViewerOrAbove, policy =>
            policy.RequireRole(AppRoles.Admin, AppRoles.Operator, AppRoles.Viewer));

        options.AddPolicy(OperatorOrAbove, policy =>
            policy.RequireRole(AppRoles.Admin, AppRoles.Operator));

        options.AddPolicy(AdminOnly, policy =>
            policy.RequireRole(AppRoles.Admin));
    }
}
