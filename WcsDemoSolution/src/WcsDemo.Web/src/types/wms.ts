export type LocationStatus = 'Free' | 'Occupied' | 'Locked' | 'Reserved' | 'Disabled'

export type ContainerStatus = 'InStock' | 'Staged' | 'InTransit' | 'Outbound'

export type InventoryTransactionType = 'Inbound' | 'Outbound' | 'Move' | 'Clearance' | 'Restore'

export type InboundOrderStatus = 'Created' | 'Receiving' | 'Completed' | 'Cancelled'

export type OutboundOrderStatus = 'Created' | 'Allocated' | 'Picking' | 'Completed' | 'Cancelled'

export type MoveOrderStatus = 'Created' | 'Executing' | 'Completed' | 'Failed' | 'Cancelled'

export interface ItemDto {
  id: number
  sku: string
  name: string
  specification: string | null
}

export interface CreateItemRequest {
  sku: string
  name: string
  specification?: string | null
}

export interface UpdateItemRequest {
  name: string
  specification?: string | null
}

export interface LocationDto {
  id: number
  code: string
  row: number
  column: number
  layer: number
  status: LocationStatus
}

export interface UpdateLocationManualRequest {
  status: LocationStatus
  hasContainer: boolean
  containerBarcode: string | null
  itemId: number | null
  quantity: number | null
  batchNo?: string | null
  remark: string | null
}

export interface ContainerViewDto {
  id: number
  barcode: string
  itemId: number
  sku: string
  itemName: string
  quantity: number
  status: ContainerStatus
  locationId: number | null
  locationCode: string | null
  row: number | null
  column: number | null
  layer: number | null
  stagingBufferId: number | null
  stagingBufferCode?: string | null
  originalLocationId: number | null
  originalLocationCode?: string | null
  stagedByTaskId: number | null
  stagedByTaskNo?: string | null
  batchNo: string
  inboundAt: string
}

export interface InventoryTransactionViewDto {
  id: number
  type: InventoryTransactionType
  itemId: number
  sku: string
  itemName: string
  quantity: number
  containerId: number | null
  containerBarcode: string | null
  fromLocationId: number | null
  fromLocationCode: string | null
  toLocationId: number | null
  toLocationCode: string | null
  fromBufferId: number | null
  fromBufferCode?: string | null
  toBufferId: number | null
  toBufferCode?: string | null
  orderNo: string | null
  occurredAt: string
}

export interface CreateOrderLineRequest {
  itemId: number
  quantity: number
}

export interface InboundOrderLineDto {
  id: number
  itemId: number
  quantity: number
  targetLocationId: number | null
}

export interface InboundOrderDto {
  id: number
  orderNo: string
  status: InboundOrderStatus
  sourceConveyorId: string | null
  createdAt: string
  lines: InboundOrderLineDto[]
}

export interface CreateInboundOrderRequest {
  orderNo?: string | null
  sourceConveyorId?: string | null
  lines: CreateOrderLineRequest[]
}

export interface OutboundOrderLineDto {
  id: number
  itemId: number
  quantity: number
  containerId: number | null
  sourceLocationId: number | null
  targetConveyorId: string | null
}

export interface OutboundOrderDto {
  id: number
  orderNo: string
  status: OutboundOrderStatus
  createdAt: string
  lines: OutboundOrderLineDto[]
}

export interface CreateOutboundOrderRequest {
  orderNo?: string | null
  lines: CreateOrderLineRequest[]
}

export interface MoveOrderLineDto {
  id: number
  containerId: number
  sourceLocationId: number | null
  sourceLocationCode?: string | null
  sourceBufferId: number | null
  sourceBufferCode?: string | null
  targetLocationId: number | null
  targetLocationCode?: string | null
  targetBufferId: number | null
  targetBufferCode?: string | null
}

export interface MoveOrderDto {
  id: number
  orderNo: string
  status: MoveOrderStatus
  parentTaskId: number | null
  parentTaskNo?: string | null
  createdAt: string
  lines: MoveOrderLineDto[]
}

export interface CreateMoveOrderRequest {
  containerId: number
  targetLocationId: number
}
