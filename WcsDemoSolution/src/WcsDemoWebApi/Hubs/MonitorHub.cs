using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using WcsDemoWebApi.Auth;

namespace WcsDemoWebApi.Hubs;

/// <summary>实时监控中心 SignalR Hub（仅向已授权的 Viewer 及以上客户端广播强类型事件）。</summary>
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class MonitorHub : Hub<IMonitorHubClient>;
