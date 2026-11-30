using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using WcsDemoWebApi.Auth;

namespace WcsDemoWebApi.Hubs;

/// <summary>实时监控中心 SignalR Hub。</summary>
[Authorize(Policy = AuthPolicies.ViewerOrAbove)]
public sealed class MonitorHub : Hub<IMonitorHubClient>;
