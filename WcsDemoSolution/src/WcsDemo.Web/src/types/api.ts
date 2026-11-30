export interface ApiResponse<T> {
  success: boolean
  data: T | null
  message: string | null
}

export interface ProblemDetails {
  status?: number
  title?: string
  detail?: string
  instance?: string
  traceId?: string
  errors?: Record<string, string[]>
}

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
