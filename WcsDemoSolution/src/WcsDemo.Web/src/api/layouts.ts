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
    buffers: draft.buffers.map((b) => ({
      code: b.code,
      layer: b.layer,
      row: b.row,
      column: b.column,
      capacity: b.capacity,
    })),
  }
}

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

export async function getCurrentLayoutApi(): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(httpClient.get<ApiResponse<PublishedLayoutDto>>('/v1/layouts/current'))
  return fromPublishedLayoutDto(dto)
}

export function listLayoutVersionsApi(): Promise<LayoutVersionSummary[]> {
  return unwrapData(httpClient.get<ApiResponse<LayoutVersionSummary[]>>('/v1/layouts/versions'))
}

export async function getLayoutVersionApi(version: number): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.get<ApiResponse<PublishedLayoutDto>>(`/v1/layouts/versions/${version}`),
  )
  return fromPublishedLayoutDto(dto)
}

export async function publishLayoutApi(draft: LayoutDraftModel): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.post<ApiResponse<PublishedLayoutDto>>('/v1/layouts/publish', toLayoutDraftDto(draft)),
  )
  return fromPublishedLayoutDto(dto)
}

export async function rollbackLayoutApi(version: number): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.post<ApiResponse<PublishedLayoutDto>>(`/v1/layouts/rollback/${version}`),
  )
  return fromPublishedLayoutDto(dto)
}
