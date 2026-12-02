using WcsDemo.Wcs.Topology;

namespace WcsDemo.Wcs.Routing;

/// <summary>同层网格 BFS 避障寻路器（载货库位障碍 + 充电桩避让 + 优先无冲突绕行）。</summary>
public sealed class RoutePlanner
{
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
