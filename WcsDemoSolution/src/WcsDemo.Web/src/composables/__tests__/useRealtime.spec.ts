import { describe, it, expect, vi, beforeEach } from 'vitest'
import { createRealtimeClient, type HubConnectionLike } from '@/composables/useRealtime'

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
})
