export type GridCellKind =
  | 'Location'
  | 'Aisle'
  | 'ChargingStation'
  | 'Buffer'
  | 'HoistAccess'
  | 'Conveyor'

export type DeviceKind = 'Shuttle' | 'Conveyor' | 'Lift'

export interface LayoutCellDto {
  layer: number
  row: number
  column: number
  kind: GridCellKind
  connectivity: string
}

export interface LayoutCellModel {
  layer: number
  row: number
  column: number
  kind: GridCellKind
  connectivity: number
}

export interface LayoutDeviceDto {
  deviceId: string
  kind: DeviceKind
  port: number
  row: number
  column: number
  layer: number
  initialBattery: number | null
}

export type LayoutDeviceModel = LayoutDeviceDto

export interface LayoutChargingStationDto {
  code: string
  layer: number
  row: number
  column: number
}

export type LayoutChargingStationModel = LayoutChargingStationDto

export interface LayoutBufferDto {
  id?: number | null
  code: string
  layer: number
  row: number
  column: number
  capacity: number
}

export type LayoutBufferModel = LayoutBufferDto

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

export interface LayoutVersionSummary {
  id: number
  versionNumber: number
  publishedAt: string
}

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

export interface PublishedLayoutModel extends LayoutDraftModel {
  warehouseId: number
  currentVersionNumber: number
  publishedAt: string
}
