/** 仓库拓扑网格类型 */
export type GridCellKind =
  | 'Location'
  | 'Aisle'
  | 'ChargingStation'
  | 'Buffer'
  | 'HoistAccess'
  | 'Conveyor'

/** 仓库仿真与调度设备类型 */
export type DeviceKind = 'Shuttle' | 'Conveyor' | 'Lift'

/** 布局单元格接口 DTO（connectivity 为逗号分隔的方向字符串，如 "North, East" 或 "None"） */
export interface LayoutCellDto {
  layer: number
  row: number
  column: number
  kind: GridCellKind
  connectivity: string
}

/** 前端画布使用的布局单元格模型（connectivity 为四向位掩码） */
export interface LayoutCellModel {
  layer: number
  row: number
  column: number
  kind: GridCellKind
  /** 四向联通位掩码（由 `connectivityCodec` 编解码，对应 GRID_DIR 位标志） */
  connectivity: number
}

/** 布局设备配置 DTO */
export interface LayoutDeviceDto {
  deviceId: string
  kind: DeviceKind
  port: number
  row: number
  column: number
  layer: number
  /** 穿梭车初始电量（0-100）；提升机与输送线为 null */
  initialBattery: number | null
}

/** 前端画布设备配置模型 */
export type LayoutDeviceModel = LayoutDeviceDto

/** 充电桩网格元数据 DTO */
export interface LayoutChargingStationDto {
  code: string
  layer: number
  row: number
  column: number
}

/** 前端画布充电桩模型 */
export type LayoutChargingStationModel = LayoutChargingStationDto

/** 缓冲位元数据 DTO */
export interface LayoutBufferDto {
  /** 服务端持久化主键（仅已发布布局返回；提交新版本草稿时由 `toLayoutDraftDto` 剥离） */
  id?: number | null
  code: string
  layer: number
  row: number
  column: number
  capacity: number
}

/** 前端画布缓冲位模型 */
export type LayoutBufferModel = LayoutBufferDto

/** 发布布局请求 DTO */
export interface LayoutDraftDto {
  warehouseName: string
  rows: number
  columns: number
  layers: number
  cells: LayoutCellDto[]
  devices: LayoutDeviceDto[]
  chargingStations: LayoutChargingStationDto[]
  buffers: LayoutBufferDto[]
}

/** 前端建模器编辑态布局草稿模型 */
export interface LayoutDraftModel {
  warehouseName: string
  rows: number
  columns: number
  layers: number
  cells: LayoutCellModel[]
  devices: LayoutDeviceModel[]
  chargingStations: LayoutChargingStationModel[]
  buffers: LayoutBufferModel[]
}

/** 历史发布布局版本摘要 */
export interface LayoutVersionSummary {
  id: number
  versionNumber: number
  publishedAt: string
}

/** 服务端返回的已发布仓库布局 DTO */
export interface PublishedLayoutDto {
  warehouseId: number
  warehouseName: string
  rows: number
  columns: number
  layers: number
  currentVersionNumber: number
  publishedAt: string
  cells: LayoutCellDto[]
  devices: LayoutDeviceDto[]
  chargingStations: LayoutChargingStationDto[]
  buffers: LayoutBufferDto[]
}

/** 前端解码后的已发布仓库布局模型 */
export interface PublishedLayoutModel extends LayoutDraftModel {
  warehouseId: number
  currentVersionNumber: number
  publishedAt: string
}
