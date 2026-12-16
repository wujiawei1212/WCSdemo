import axios, {
  type AxiosAdapter,
  type AxiosError,
  type AxiosInstance,
  type AxiosResponse,
} from 'axios'
import { ApiError, type ApiResponse, type ProblemDetails } from '@/types/api'

/** HTTP 认证与鉴权回调钩子（由应用入口注入，避免与 Store/Router 循环引用） */
export interface HttpAuthHooks {
  getToken: () => string | null
  onUnauthorized: () => void
  onForbidden: (message: string) => void
}

/** 创建独立 Axios 客户端的可选配置项 */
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

/** 注入全局 HTTP 认证钩子（Token 读取与 401/403 处理） */
export function configureHttpAuth(hooks: Partial<HttpAuthHooks>): void {
  activeHooks = { ...activeHooks, ...hooks }
}

/** 按 RFC 7807 ProblemDetails 优先级提取后端错误摘要（detail > errors 首条 > title） */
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

/** 创建带 JWT 注入与统一错误处理拦截器的 Axios 实例 */
export function createHttpClient(options?: Partial<CreateHttpOptions>): AxiosInstance {
  const instance = axios.create({
    baseURL: options?.baseURL ?? '/api',
    timeout: 15000,
    headers: { 'Content-Type': 'application/json' },
    adapter: options?.adapter,
  })

  // 每次请求动态读取，支持运行时先创建实例、后通过 configureHttpAuth 注入回调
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
        // 登录接口返回 401 属于账号密码错误，不触发全局失效登出跳转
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

/** 全局默认 Axios 客户端实例（baseURL 为 `/api`） */
export const httpClient = createHttpClient()

/** 统一解包后端 `ApiResponse<T>`，当 `success=false` 或 `data` 为空时抛出 `ApiError` */
export async function unwrapData<T>(request: Promise<AxiosResponse<ApiResponse<T>>>): Promise<T> {
  const response = await request
  const body = response.data
  if (!body || !body.success || body.data === null || body.data === undefined) {
    throw new ApiError(response.status, body?.message || '接口未返回有效数据')
  }
  return body.data
}

/** 统一解包无业务数据返回的 `ApiResponse<unknown>`，成功时返回服务端提示消息 */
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
