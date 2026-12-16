import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { TransferTaskStatus, TransferTaskType } from '@/types/realtime'
import type { TaskEventDto, TaskStepDto, TransferTaskDto } from '@/types/wcs'

/** 搬运任务列表查询条件 */
export interface ListTasksQuery {
  status?: TransferTaskStatus | null
  type?: TransferTaskType | null
  take?: number
}

/** 按状态与类型查询 WCS 搬运任务列表 */
export function listTasksApi(query?: ListTasksQuery): Promise<TransferTaskDto[]> {
  const params: Record<string, string | number> = {}
  if (query?.status) params.status = query.status
  if (query?.type) params.type = query.type
  if (query?.take != null) params.take = query.take
  return unwrapData(httpClient.get<ApiResponse<TransferTaskDto[]>>('/v1/tasks', { params }))
}

/** 根据任务编号查询任务详情 */
export function getTaskByNoApi(taskNo: string): Promise<TransferTaskDto> {
  return unwrapData(
    httpClient.get<ApiResponse<TransferTaskDto>>(`/v1/tasks/${encodeURIComponent(taskNo)}`),
  )
}

/** 查询指定任务的执行步骤明细（按 segmentIndex 排序） */
export function listTaskStepsApi(taskId: number): Promise<TaskStepDto[]> {
  return unwrapData(httpClient.get<ApiResponse<TaskStepDto[]>>(`/v1/tasks/${taskId}/steps`))
}

/** 查询指定任务的调度事件日志（等待预约/改道/清障/故障等） */
export function listTaskEventsApi(taskId: number): Promise<TaskEventDto[]> {
  return unwrapData(httpClient.get<ApiResponse<TaskEventDto[]>>(`/v1/tasks/${taskId}/events`))
}

/** 将失败任务重新入队，由调度引擎重新规划执行 */
export function requeueTaskApi(taskId: number): Promise<TransferTaskDto> {
  return unwrapData(httpClient.post<ApiResponse<TransferTaskDto>>(`/v1/tasks/${taskId}/requeue`))
}

/** 按任务确认出库货物已在输送线端被人工搬离，完成任务并释放站台 */
export function confirmTaskPickupApi(taskId: number): Promise<TransferTaskDto> {
  return unwrapData(
    httpClient.post<ApiResponse<TransferTaskDto>>(`/v1/tasks/${taskId}/confirm-pickup`),
  )
}
