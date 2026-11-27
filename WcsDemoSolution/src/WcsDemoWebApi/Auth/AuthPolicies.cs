using Microsoft.AspNetCore.Authorization;
using WcsDemo.Infrastructure.Identity;

namespace WcsDemoWebApi.Auth;

/// <summary>系统 RBAC 授权策略定义。</summary>
public static class AuthPolicies
{
    public const string ViewerOrAbove = "ViewerOrAbove";
    public const string OperatorOrAbove = "OperatorOrAbove";
    public const string AdminOnly = "AdminOnly";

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
