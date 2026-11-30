import axios, {
  type AxiosAdapter,
  type AxiosError,
  type AxiosInstance,
  type AxiosResponse,
} from 'axios'
import { ApiError, type ApiResponse, type ProblemDetails } from '@/types/api'

export interface HttpAuthHooks {
  getToken: () => string | null
  onUnauthorized: () => void
  onForbidden: (message: string) => void
}

export interface CreateHttpOptions extends HttpAuthHooks {
  baseURL?: string
  adapter?: AxiosAdapter
}

const defaultHooks: HttpAuthHooks = {
  getToken: () => null,
  onUnauthorized: () => {},
  onForbidden: () => {},
}

let activeHooks: HttpAuthHooks = { ...defaultHooks }

export function configureHttpAuth(hooks: Partial<HttpAuthHooks>): void {
  activeHooks = { ...activeHooks, ...hooks }
}

function extractProblemMessage(data: unknown, fallback: string): { title: string; detail: string; traceId?: string } {
  if (data && typeof data === 'object') {
    const pd = data as ProblemDetails
    if (pd.detail && pd.detail.trim().length > 0) {
      return { title: pd.title || fallback, detail: pd.detail, traceId: pd.traceId }
    }
    if (pd.errors) {
      const firstKey = Object.keys(pd.errors)[0]
      const firstMsg = firstKey ? pd.errors[firstKey]?.[0] : undefined
      if (firstMsg) {
        return { title: pd.title || fallback, detail: firstMsg, traceId: pd.traceId }
      }
    }
    if (pd.title) {
      return { title: pd.title, detail: pd.title, traceId: pd.traceId }
    }
  }
  return { title: fallback, detail: fallback }
}

export function createHttpClient(options?: Partial<CreateHttpOptions>): AxiosInstance {
  const instance = axios.create({
    baseURL: options?.baseURL ?? '/api',
    timeout: 15000,
    headers: { 'Content-Type': 'application/json' },
    adapter: options?.adapter,
  })

  const getHooks = (): HttpAuthHooks => ({
    getToken: options?.getToken ?? activeHooks.getToken,
    onUnauthorized: options?.onUnauthorized ?? activeHooks.onUnauthorized,
    onForbidden: options?.onForbidden ?? activeHooks.onForbidden,
  })

  instance.interceptors.request.use((config) => {
    const token = getHooks().getToken()
    if (token) {
      config.headers = config.headers ?? {}
      config.headers.Authorization = `Bearer ${token}`
    }
    return config
  })

  instance.interceptors.response.use(
    (response) => response,
    (error: AxiosError<ProblemDetails>) => {
      const status = error.response?.status ?? 0
      const hooks = getHooks()
      const defaultMsg =
        status === 0
          ? '无法连接服务器，请检查后端服务是否启动'
          : status === 401
            ? '登录状态已失效，请重新登录'
            : status === 403
              ? '当前账号无权执行该操作'
              : `请求失败（HTTP ${status}）`

      const parsed = extractProblemMessage(error.response?.data, defaultMsg)

      if (status === 401) {
        const requestUrl = error.config?.url ?? ''
        if (!requestUrl.includes('/auth/login')) {
          hooks.onUnauthorized()
        }
      } else if (status === 403) {
        hooks.onForbidden(parsed.detail)
      }

      return Promise.reject(new ApiError(status, parsed.detail, parsed.title, parsed.traceId))
    },
  )

  return instance
}

export const httpClient = createHttpClient()

export async function unwrapData<T>(request: Promise<AxiosResponse<ApiResponse<T>>>): Promise<T> {
  const response = await request
  const body = response.data
  if (!body || !body.success || body.data === null || body.data === undefined) {
    throw new ApiError(response.status, body?.message || '接口未返回有效数据')
  }
  return body.data
}

export async function unwrapVoid(
  request: Promise<AxiosResponse<ApiResponse<unknown>>>,
): Promise<string> {
  const response = await request
  const body = response.data
  if (!body || !body.success) {
    throw new ApiError(response.status, body?.message || '操作失败')
  }
  return body.message ?? ''
}
