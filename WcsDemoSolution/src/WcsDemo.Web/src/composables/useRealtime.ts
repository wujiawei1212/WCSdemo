import { ref, type Ref } from 'vue'
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useAuthStore } from '@/stores/auth'
import type { MonitorEventMap } from '@/types/realtime'

export type RealtimeStatus = 'disconnected' | 'connecting' | 'connected' | 'reconnecting'

export interface HubConnectionLike {
  start(): Promise<void>
  stop(): Promise<void>
  on(eventName: string, handler: (...args: unknown[]) => void): void
  off(eventName: string, handler: (...args: unknown[]) => void): void
  onreconnecting(callback: (error?: Error) => void): void
  onreconnected(callback: (connectionId?: string) => void): void
  onclose(callback: (error?: Error) => void): void
}

export interface RealtimeClient {
  status: Ref<RealtimeStatus>
  connect(): Promise<void>
  disconnect(): Promise<void>
  on<K extends keyof MonitorEventMap>(
    event: K,
    handler: (payload: MonitorEventMap[K]) => void,
  ): () => void
}

export function createRealtimeClient(connectionFactory: () => HubConnectionLike): RealtimeClient {
  const status = ref<RealtimeStatus>('disconnected')
  let connection: HubConnectionLike | null = null
  const handlers = new Map<string, Set<(payload: unknown) => void>>()

  function ensureConnection(): HubConnectionLike {
    if (connection) return connection
    const conn = connectionFactory()
    conn.onreconnecting(() => {
      status.value = 'reconnecting'
    })
    conn.onreconnected(() => {
      status.value = 'connected'
    })
    conn.onclose(() => {
      status.value = 'disconnected'
    })

    for (const [event, set] of handlers.entries()) {
      for (const fn of set) {
        conn.on(event, fn)
      }
    }
    connection = conn
    return conn
  }

  async function connect(): Promise<void> {
    if (status.value === 'connected' || status.value === 'connecting') return
    status.value = 'connecting'
    try {
      const conn = ensureConnection()
      await conn.start()
      status.value = 'connected'
    } catch (err) {
      status.value = 'disconnected'
      throw err
    }
  }

  async function disconnect(): Promise<void> {
    if (!connection) {
      status.value = 'disconnected'
      return
    }
    const target = connection
    connection = null
    try {
      await target.stop()
    } finally {
      status.value = 'disconnected'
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
