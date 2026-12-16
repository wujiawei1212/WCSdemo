/** 后端统一业务响应包装信封 */
export interface ApiResponse<T> {
  success: boolean
  data: T | null
  message: string | null
}

/** ASP.NET Core RFC 7807 标准异常详情载荷 */
export interface ProblemDetails {
  status?: number
  title?: string
  detail?: string
  instance?: string
  traceId?: string
  errors?: Record<string, string[]>
}

/** 前端统一接口异常对象（承载 HTTP 状态码、后端错误摘要与链路追踪 ID） */
export class ApiError extends Error {
  readonly status: number
  readonly title: string
  readonly detail: string
  readonly traceId?: string

  constructor(status: number, message: string, title = '请求失败', traceId?: string) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.title = title
    this.detail = message
    this.traceId = traceId
  }
}
