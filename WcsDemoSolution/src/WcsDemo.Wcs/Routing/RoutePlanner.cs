using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>同层网格 BFS 避障寻路器（载货库位障碍 + 充电桩避让 + 优先无冲突绕行）。</summary>
public sealed class RoutePlanner
{
    /// <summary>
    /// 使用 BFS 在同层网格中规划从起点到终点的最短可行路径。
    /// </summary>
    /// <remarks>
    /// 当 <paramref name="preferConflictFree"/> 为 <c>true</c> 且提供了 <paramref name="dynamicAvoidCells"/> 时，
    /// 先尝试绕开所有动态占位；若无路且允许回退（<paramref name="allowFallbackOnDynamicBlock"/>），
    /// 再放宽动态占位重算仅满足静态硬约束的路径交由移动窗口协调等待。
    /// </remarks>
    public IReadOnlyList<GridCoord>? FindPath(
        WcsGridTopology topology,
        GridCoord start,
        GridCoord goal,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells,
        IReadOnlySet<GridCoord> occupiedChargingStations,
        IReadOnlySet<GridCoord>? dynamicAvoidCells = null,
        bool preferConflictFree = true,
        bool allowFallbackOnDynamicBlock = true,
        bool avoidGoalIfDynamicBlocked = false,
        bool allowHoistAccess = false)
    {
        ArgumentNullException.ThrowIfNull(topology);
        ArgumentNullException.ThrowIfNull(blockedCargoCells);
        ArgumentNullException.ThrowIfNull(occupiedChargingStations);

        if (start.Layer != goal.Layer || !topology.Contains(start) || !topology.Contains(goal))
            return null;

        if (start == goal)
            return [start];

        if (preferConflictFree && dynamicAvoidCells is { Count: > 0 })
        {
            var conflictFree = RunBfs(
                topology,
                start,
                goal,
                isLoaded,
                blockedCargoCells,
                occupiedChargingStations,
                dynamicAvoidCells,
                avoidGoalIfDynamicBlocked,
                allowHoistAccess);
            if (conflictFree is not null || !allowFallbackOnDynamicBlock)
                return conflictFree;
        }

        return RunBfs(
            topology,
            start,
            goal,
            isLoaded,
            blockedCargoCells,
            occupiedChargingStations,
            dynamicAvoidCells: null,
            avoidGoalIfDynamicBlocked: false,
            allowHoistAccess);
    }

    private static IReadOnlyList<GridCoord>? RunBfs(
        WcsGridTopology topology,
        GridCoord start,
        GridCoord goal,
        bool isLoaded,
        IReadOnlySet<GridCoord> blockedCargoCells,
        IReadOnlySet<GridCoord> occupiedChargingStations,
        IReadOnlySet<GridCoord>? dynamicAvoidCells,
        bool avoidGoalIfDynamicBlocked,
        bool allowHoistAccess)
    {
        var queue = new Queue<GridCoord>();
        var visited = new HashSet<GridCoord> { start };
        var parent = new Dictionary<GridCoord, GridCoord>();
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var next in topology.GetNeighbors(current))
            {
                if (visited.Contains(next))
                    continue;

                // 默认同层寻路禁止经过或进入提升机井道格（起点自身若是井道格允许迈出逃逸）
                if (!allowHoistAccess && topology.IsHoistAccess(next))
                    continue;

                if (next != goal)
                {
                    if (occupiedChargingStations.Contains(next))
                        continue;

                    // 载货穿梭车严禁穿越有货库位或有货输送线格（仅终点格放行，供放货入位）
                    if (isLoaded && blockedCargoCells.Contains(next))
                        continue;

                    if (dynamicAvoidCells is not null && dynamicAvoidCells.Contains(next))
                        continue;
                }
                else
                {
                    // 终点若是被他车充电占用的充电桩也不允许进入
                    if (occupiedChargingStations.Contains(next))
                        continue;

                    // 严格无冲突模式（如待命/让道/切梯逼近）下，终点本身若被动态占位也视为不可用
                    if (avoidGoalIfDynamicBlocked && dynamicAvoidCells is not null && dynamicAvoidCells.Contains(next))
                        continue;
                }

                visited.Add(next);
                parent[next] = current;

                if (next == goal)
                {
                    var path = new List<GridCoord> { next };
                    while (path[^1] != start)
                        path.Add(parent[path[^1]]);
                    path.Reverse();
                    return path;
                }

                queue.Enqueue(next);
            }
        }

        return null;
    }
}
