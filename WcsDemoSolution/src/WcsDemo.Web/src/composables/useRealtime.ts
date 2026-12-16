import { ref, type Ref } from 'vue'
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useAuthStore } from '@/stores/auth'
import type { MonitorEventMap } from '@/types/realtime'

/** SignalR 实时连接状态 */
export type RealtimeStatus = 'disconnected' | 'connecting' | 'connected' | 'reconnecting'

/** SignalR HubConnection 最小抽象接口（便于单测注入 Mock 连接对象） */
export interface HubConnectionLike {
  start(): Promise<void>
  stop(): Promise<void>
  on(eventName: string, handler: (...args: unknown[]) => void): void
  off(eventName: string, handler: (...args: unknown[]) => void): void
  onreconnecting(callback: (error?: Error) => void): void
  onreconnected(callback: (connectionId?: string) => void): void
  onclose(callback: (error?: Error) => void): void
}

/** 实时监控客户端契约（支持强类型事件订阅与返回退订函数） */
export interface RealtimeClient {
  status: Ref<RealtimeStatus>
  connect(): Promise<void>
  disconnect(): Promise<void>
  on<K extends keyof MonitorEventMap>(
    event: K,
    handler: (payload: MonitorEventMap[K]) => void,
  ): () => void
}

/** 创建带连接代次防护与自动重绑机制的 SignalR 实时客户端 */
export function createRealtimeClient(connectionFactory: () => HubConnectionLike): RealtimeClient {
  const status = ref<RealtimeStatus>('disconnected')
  let connection: HubConnectionLike | null = null
  // 连接代次计数：防止并发 connect/disconnect 时过期异步连接完成回调覆盖最新连接状态
  let epoch = 0
  const handlers = new Map<string, Set<(payload: unknown) => void>>()

  function ensureConnection(): HubConnectionLike {
    if (connection) return connection
    const conn = connectionFactory()
    const capturedConn = conn
    // 仅当回调来源仍为当前活跃连接实例时更新状态，避免旧连接关闭事件误置位
    conn.onreconnecting(() => {
      if (connection === capturedConn) {
        status.value = 'reconnecting'
      }
    })
    conn.onreconnected(() => {
      if (connection === capturedConn) {
        status.value = 'connected'
      }
    })
    conn.onclose(() => {
      if (connection === capturedConn) {
        status.value = 'disconnected'
      }
    })

    // 将断连前已注册的业务监听同步挂载到新建连接实例上
    for (const [event, set] of handlers.entries()) {
      for (const fn of set) {
        conn.on(event, fn)
      }
    }
    connection = conn
    return conn
  }

  async function connect(): Promise<void> {
    if (
      status.value === 'connected' ||
      status.value === 'connecting' ||
      status.value === 'reconnecting'
    ) {
      return
    }
    const currentEpoch = ++epoch
    status.value = 'connecting'
    try {
      const conn = ensureConnection()
      await conn.start()
      // 若 start() 期间调用方已执行 disconnect()，立即停止这条已过期的连接
      if (currentEpoch !== epoch || connection !== conn) {
        await conn.stop().catch(() => {})
        if (!connection) {
          status.value = 'disconnected'
        }
        return
      }
      status.value = 'connected'
    } catch (err) {
      if (currentEpoch === epoch) {
        status.value = 'disconnected'
      }
      throw err
    }
  }

  async function disconnect(): Promise<void> {
    epoch++
    if (!connection) {
      status.value = 'disconnected'
      return
    }
    const target = connection
    connection = null
    status.value = 'disconnected'
    try {
      await target.stop()
    } finally {
      if (!connection) {
        status.value = 'disconnected'
      }
    }
  }

  function on<K extends keyof MonitorEventMap>(
    event: K,
    handler: (payload: MonitorEventMap[K]) => void,
  ): () => void {
    const key = String(event)
    const wrapped = handler as unknown as (payload: unknown) => void
    if (!handlers.has(key)) {
      handlers.set(key, new Set())
    }
    handlers.get(key)!.add(wrapped)
    connection?.on(key, wrapped)

    return () => {
      handlers.get(key)?.delete(wrapped)
      connection?.off(key, wrapped)
    }
  }

  return {
    status,
    connect,
    disconnect,
    on,
  }
}

let singletonClient: RealtimeClient | null = null

/** 获取全局复用的 `/hubs/monitor` SignalR 实时监控客户端单例 */
export function useRealtime(): RealtimeClient {
  if (!singletonClient) {
    singletonClient = createRealtimeClient(() => {
      const authStore = useAuthStore()
      return new HubConnectionBuilder()
        .withUrl('/hubs/monitor', {
          accessTokenFactory: () => authStore.token ?? '',
        })
        .withAutomaticReconnect([0, 2000, 5000, 10000])
        .configureLogging(LogLevel.Warning)
        .build() as unknown as HubConnectionLike
    })
  }
  return singletonClient
}

/** 登出或 401 失效时关闭并重置 SignalR 单例，避免跨账号复用旧 Token 连接 */
export async function disconnectRealtime(): Promise<void> {
  if (!singletonClient) return
  const current = singletonClient
  singletonClient = null
  await current.disconnect().catch(() => {})
}
