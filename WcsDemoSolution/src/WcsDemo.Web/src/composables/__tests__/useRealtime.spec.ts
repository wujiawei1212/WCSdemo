import { describe, it, expect, vi, beforeEach } from 'vitest'
import {
  createRealtimeClient,
  disconnectRealtime,
  useRealtime,
  type HubConnectionLike,
} from '@/composables/useRealtime'

function createFakeConnection(): HubConnectionLike & {
  emit: (event: string, payload: unknown) => void
  startMock: ReturnType<typeof vi.fn>
  stopMock: ReturnType<typeof vi.fn>
} {
  const listeners = new Map<string, Set<(...args: unknown[]) => void>>()
  const startMock = vi.fn().mockResolvedValue(undefined)
  const stopMock = vi.fn().mockResolvedValue(undefined)

  return {
    startMock,
    stopMock,
    start: startMock,
    stop: stopMock,
    on(event: string, handler: (...args: unknown[]) => void) {
      if (!listeners.has(event)) listeners.set(event, new Set())
      listeners.get(event)!.add(handler)
    },
    off(event: string, handler: (...args: unknown[]) => void) {
      listeners.get(event)?.delete(handler)
    },
    onreconnecting: vi.fn(),
    onreconnected: vi.fn(),
    onclose: vi.fn(),
    emit(event: string, payload: unknown) {
      listeners.get(event)?.forEach((fn) => fn(payload))
    },
  }
}

describe('useRealtime SignalR 封装', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })

  it('支持类型化事件订阅、分发与取消订阅', async () => {
    const fake = createFakeConnection()
    const client = createRealtimeClient(() => fake)

    const received: number[] = []
    const unsubscribe = client.on('LayoutPublished', (ev) => {
      received.push(ev.versionNumber)
    })

    await client.connect()
    expect(client.status.value).toBe('connected')

    fake.emit('LayoutPublished', { warehouseId: 1, versionNumber: 5, publishedAt: '2026-11-30T10:00:00Z' })
    expect(received).toEqual([5])

    unsubscribe()
    fake.emit('LayoutPublished', { warehouseId: 1, versionNumber: 6, publishedAt: '2026-11-30T10:05:00Z' })
    expect(received).toEqual([5])

    await client.disconnect()
    expect(client.status.value).toBe('disconnected')
  })

  it('正确响应重连中、重连成功与关闭状态回调', async () => {
    let onReconnectingCb: ((err?: Error) => void) | undefined
    let onReconnectedCb: ((id?: string) => void) | undefined
    let onCloseCb: ((err?: Error) => void) | undefined
    const fake = createFakeConnection()
    fake.onreconnecting = vi.fn((cb) => {
      onReconnectingCb = cb
    })
    fake.onreconnected = vi.fn((cb) => {
      onReconnectedCb = cb
    })
    fake.onclose = vi.fn((cb) => {
      onCloseCb = cb
    })

    const client = createRealtimeClient(() => fake)
    await client.connect()
    expect(client.status.value).toBe('connected')

    onReconnectingCb?.(new Error('network'))
    expect(client.status.value).toBe('reconnecting')

    onReconnectedCb?.('conn-2')
    expect(client.status.value).toBe('connected')

    onCloseCb?.()
    expect(client.status.value).toBe('disconnected')
  })

  it('connect 尚未完成时调用 disconnect 不会误将状态置回 connected', async () => {
    let resolveStart!: () => void
    const fake = createFakeConnection()
    fake.start = vi.fn(
      () =>
        new Promise<void>((resolve) => {
          resolveStart = resolve
        }),
    )

    const client = createRealtimeClient(() => fake)
    const connectPromise = client.connect()
    expect(client.status.value).toBe('connecting')

    await client.disconnect()
    expect(client.status.value).toBe('disconnected')

    resolveStart()
    await connectPromise
    expect(client.status.value).toBe('disconnected')
    expect(fake.stopMock).toHaveBeenCalled()
  })

  it('disconnect 后旧连接的重连回调不会覆盖当前状态，且 disconnectRealtime 会重置单例', async () => {
    let onReconnectingCb: ((err?: Error) => void) | undefined
    const fake = createFakeConnection()
    fake.onreconnecting = vi.fn((cb) => {
      onReconnectingCb = cb
    })

    const client = createRealtimeClient(() => fake)
    await client.connect()
    await client.disconnect()
    expect(client.status.value).toBe('disconnected')

    onReconnectingCb?.(new Error('stale'))
    expect(client.status.value).toBe('disconnected')

    const first = useRealtime()
    expect(useRealtime()).toBe(first)
    await disconnectRealtime()
    const second = useRealtime()
    expect(second).not.toBe(first)
    await disconnectRealtime()
  })

  it('处于 reconnecting 状态时调用 connect 不会重复 start 或破坏重连状态', async () => {
    let onReconnectingCb: ((err?: Error) => void) | undefined
    let onReconnectedCb: ((id?: string) => void) | undefined
    const fake = createFakeConnection()
    fake.onreconnecting = vi.fn((cb) => {
      onReconnectingCb = cb
    })
    fake.onreconnected = vi.fn((cb) => {
      onReconnectedCb = cb
    })

    const client = createRealtimeClient(() => fake)
    await client.connect()
    expect(fake.startMock).toHaveBeenCalledTimes(1)

    onReconnectingCb?.(new Error('network drop'))
    expect(client.status.value).toBe('reconnecting')

    await client.connect()
    expect(fake.startMock).toHaveBeenCalledTimes(1)
    expect(client.status.value).toBe('reconnecting')

    onReconnectedCb?.('conn-reconnected')
    expect(client.status.value).toBe('connected')
  })

  it('connectionFactory 同步抛错时将状态恢复为 disconnected 并允许后续重试连接', async () => {
    const fake = createFakeConnection()
    let shouldThrow = true
    const client = createRealtimeClient(() => {
      if (shouldThrow) {
        throw new Error('token factory failed')
      }
      return fake
    })

    await expect(client.connect()).rejects.toThrow('token factory failed')
    expect(client.status.value).toBe('disconnected')

    shouldThrow = false
    await client.connect()
    expect(client.status.value).toBe('connected')
    expect(fake.startMock).toHaveBeenCalledTimes(1)
  })
})
