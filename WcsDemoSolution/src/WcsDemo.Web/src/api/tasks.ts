import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { TransferTaskStatus, TransferTaskType } from '@/types/realtime'
import type { TaskEventDto, TaskStepDto, TransferTaskDto } from '@/types/wcs'

export interface ListTasksQuery {
  status?: TransferTaskStatus | null
  type?: TransferTaskType | null
  take?: number
}

export function listTasksApi(query?: ListTasksQuery): Promise<TransferTaskDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.status) params.status = query.status
  if (query?.type) params.type = query.type
  if (query?.take != null) params.take = query.take
  return unwrapData(httpClient.get<ApiResponse<TransferTaskDto[]>>('/v1/tasks', { params }))
}

export function getTaskByNoApi(taskNo: string): Promise<TransferTaskDto> {
  return unwrapData(
    httpClient.get<ApiResponse<TransferTaskDto>>(`/v1/tasks/${encodeURIComponent(taskNo)}`),
  )
}

export function listTaskStepsApi(taskId: number): Promise<TaskStepDto[]> {
  return unwrapData(httpClient.get<ApiResponse<TaskStepDto[]>>(`/v1/tasks/${taskId}/steps`))
}

export function listTaskEventsApi(taskId: number): Promise<TaskEventDto[]> {
  return unwrapData(httpClient.get<ApiResponse<TaskEventDto[]>>(`/v1/tasks/${taskId}/events`))
}

export function requeueTaskApi(taskId: number): Promise<TransferTaskDto> {
  return unwrapData(httpClient.post<ApiResponse<TransferTaskDto>>(`/v1/tasks/${taskId}/requeue`))
}

export function confirmTaskPickupApi(taskId: number): Promise<TransferTaskDto> {
  return unwrapData(
    httpClient.post<ApiResponse<TransferTaskDto>>(`/v1/tasks/${taskId}/confirm-pickup`),
  )
}
