import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  LayoutDraftDto,
  LayoutDraftModel,
  LayoutVersionSummary,
  PublishedLayoutDto,
  PublishedLayoutModel,
} from '@/types/layout'
import { formatGridDirection, parseGridDirection } from '@/utils/connectivityCodec'

/** 将前端画布布局草稿转换为发布接口 DTO（将位掩码编码为方向字符串，并剥离缓冲位数据库 id） */
export function toLayoutDraftDto(draft: LayoutDraftModel): LayoutDraftDto {
  return {
    warehouseName: draft.warehouseName,
    rows: draft.rows,
    columns: draft.columns,
    layers: draft.layers,
    cells: draft.cells.map((c) => ({
      layer: c.layer,
      row: c.row,
      column: c.column,
      kind: c.kind,
      connectivity: formatGridDirection(c.connectivity),
    })),
    devices: draft.devices.map((d) => ({ ...d })),
    chargingStations: draft.chargingStations.map((s) => ({ ...s })),
    // 发布新版本时由后端重新分配缓冲位主键，剥离历史 id 防止导出信封或跨版本发布带入旧库记录标识
    buffers: draft.buffers.map((b) => ({
      code: b.code,
      layer: b.layer,
      row: b.row,
      column: b.column,
      capacity: b.capacity,
    })),
  }
}

/** 将后端发布的布局 DTO 转换为前端画布模型（方向字符串解码为四向位掩码） */
export function fromPublishedLayoutDto(dto: PublishedLayoutDto): PublishedLayoutModel {
  return {
    warehouseId: dto.warehouseId,
    warehouseName: dto.warehouseName,
    rows: dto.rows,
    columns: dto.columns,
    layers: dto.layers,
    currentVersionNumber: dto.currentVersionNumber,
    publishedAt: dto.publishedAt,
    cells: dto.cells.map((c) => ({
      layer: c.layer,
      row: c.row,
      column: c.column,
      kind: c.kind,
      connectivity: parseGridDirection(c.connectivity),
    })),
    devices: dto.devices.map((d) => ({ ...d })),
    chargingStations: dto.chargingStations.map((s) => ({ ...s })),
    buffers: dto.buffers.map((b) => ({ ...b })),
  }
}

/** 获取当前已生效的仓库布局 */
export async function getCurrentLayoutApi(): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(httpClient.get<ApiResponse<PublishedLayoutDto>>('/v1/layouts/current'))
  return fromPublishedLayoutDto(dto)
}

/** 查询历史发布布局版本摘要列表 */
export function listLayoutVersionsApi(): Promise<LayoutVersionSummary[]> {
  return unwrapData(httpClient.get<ApiResponse<LayoutVersionSummary[]>>('/v1/layouts/versions'))
}

/** 获取指定版本号的历史布局快照 */
export async function getLayoutVersionApi(version: number): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.get<ApiResponse<PublishedLayoutDto>>(`/v1/layouts/versions/${version}`),
  )
  return fromPublishedLayoutDto(dto)
}

/** 发布布局草稿生成新版本并同步全仓拓扑与设备 */
export async function publishLayoutApi(draft: LayoutDraftModel): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.post<ApiResponse<PublishedLayoutDto>>('/v1/layouts/publish', toLayoutDraftDto(draft)),
  )
  return fromPublishedLayoutDto(dto)
}

/** 回滚并激活指定历史布局版本 */
export async function rollbackLayoutApi(version: number): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.post<ApiResponse<PublishedLayoutDto>>(`/v1/layouts/rollback/${version}`),
  )
  return fromPublishedLayoutDto(dto)
}
