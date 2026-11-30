import { describe, it, expect, vi } from 'vitest'
import type { AxiosAdapter, InternalAxiosRequestConfig } from 'axios'
import { createHttpClient, unwrapVoid } from '@/api/http'
import { ApiError } from '@/types/api'

describe('http 客户端拦截器', () => {
  it('自动注入 Authorization Bearer 令牌并解包 ApiResponse', async () => {
    let capturedAuth: string | undefined
    const adapter: AxiosAdapter = async (config: InternalAxiosRequestConfig) => {
      capturedAuth = String(config.headers.Authorization ?? '')
      return {
        data: { success: true, data: { value: 42 }, message: null },
        status: 200,
        statusText: 'OK',
        headers: {},
        config,
      }
    }

    const client = createHttpClient({
      adapter,
      getToken: () => 'jwt-token-123',
      onUnauthorized: vi.fn(),
      onForbidden: vi.fn(),
    })

    const res = await client.get<{ success: boolean; data: { value: number } }>('/v1/test')
    expect(capturedAuth).toBe('Bearer jwt-token-123')
    expect(res.data.data.value).toBe(42)
  })

  it('401 触发 onUnauthorized 并抛出带 ProblemDetails 详情的 ApiError', async () => {
    const onUnauthorized = vi.fn()
    const adapter: AxiosAdapter = async (config: InternalAxiosRequestConfig) => {
      throw {
        isAxiosError: true,
        config,
        response: {
          status: 401,
          data: { status: 401, title: '未授权访问', detail: '账号已停用' },
        },
      }
    }

    const client = createHttpClient({
      adapter,
      getToken: () => 'expired',
      onUnauthorized,
      onForbidden: vi.fn(),
    })

    await expect(client.get('/v1/auth/me')).rejects.toMatchObject({
      status: 401,
      message: '账号已停用',
    } satisfies Partial<ApiError>)
    expect(onUnauthorized).toHaveBeenCalledTimes(1)
  })

  it('403 触发 onForbidden 且不触发登出', async () => {
    const onUnauthorized = vi.fn()
    const onForbidden = vi.fn()
    const adapter: AxiosAdapter = async (config: InternalAxiosRequestConfig) => {
      throw {
        isAxiosError: true,
        config,
        response: {
          status: 403,
          data: { status: 403, title: '无权限', detail: '仅管理员可发布布局' },
        },
      }
    }

    const client = createHttpClient({
      adapter,
      getToken: () => 'operator-jwt',
      onUnauthorized,
      onForbidden,
    })

    await expect(client.post('/v1/layouts/publish', {})).rejects.toMatchObject({
      status: 403,
      message: '仅管理员可发布布局',
    } satisfies Partial<ApiError>)
    expect(onForbidden).toHaveBeenCalledWith('仅管理员可发布布局')
    expect(onUnauthorized).not.toHaveBeenCalled()
  })

  it('unwrapVoid 对 data 为 null 但 success 为 true 的响应返回提示消息', async () => {
    const msg = await unwrapVoid(
      Promise.resolve({
        status: 200,
        data: { success: true, data: null, message: '已向设备 SHUTTLE-01 发送清故障指令' },
      } as never),
    )
    expect(msg).toBe('已向设备 SHUTTLE-01 发送清故障指令')

    await expect(
      unwrapVoid(
        Promise.resolve({
          status: 200,
          data: { success: false, data: null, message: '执行失败' },
        } as never),
      ),
    ).rejects.toThrow('执行失败')
  })
})
