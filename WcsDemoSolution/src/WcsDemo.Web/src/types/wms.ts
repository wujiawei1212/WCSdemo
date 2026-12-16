/** 货位业务状态（Locked 入库锁定；Reserved 出库预留） */
export type LocationStatus = 'Free' | 'Occupied' | 'Locked' | 'Reserved' | 'Disabled'

/** 容器生命周期状态（Staged 表示清障暂存至缓冲位） */
export type ContainerStatus = 'InStock' | 'Staged' | 'InTransit' | 'Outbound'

/** 库存流水变动类型 */
export type InventoryTransactionType = 'Inbound' | 'Outbound' | 'Move' | 'Clearance' | 'Restore'

/** 入库单状态 */
export type InboundOrderStatus = 'Created' | 'Receiving' | 'Completed' | 'Cancelled'

/** 出库单状态 */
export type OutboundOrderStatus = 'Created' | 'Allocated' | 'Picking' | 'Completed' | 'Cancelled'

/** 移库单状态 */
export type MoveOrderStatus = 'Created' | 'Executing' | 'Completed' | 'Failed' | 'Cancelled'

/** 物料主数据 DTO */
export interface ItemDto {
  id: number
  sku: string
  name: string
  specification: string | null
}

/** 创建物料请求载荷 */
export interface CreateItemRequest {
  sku: string
  name: string
  specification?: string | null
}

/** 更新物料请求载荷 */
export interface UpdateItemRequest {
  name: string
  specification?: string | null
}

/** 货位视图 DTO */
export interface LocationDto {
  id: number
  code: string
  row: number
  column: number
  layer: number
  status: LocationStatus
}

/** 人工盘点/手动修正库位状态请求载荷 */
export interface UpdateLocationManualRequest {
  status: LocationStatus
  hasContainer: boolean
  containerBarcode: string | null
  itemId: number | null
  quantity: number | null
  batchNo?: string | null
  remark: string | null
}

/** 容器库存视图 DTO（含清障暂存至缓冲位的追溯信息） */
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
  /** 清障暂存所在缓冲位主键（与 `LayoutBufferDto.id` 一一对应，用于画布 1:1 映射暂存角标） */
  stagingBufferId: number | null
  /** 可选缓冲位编码（兼容未返回该展示字段的旧接口） */
  stagingBufferCode?: string | null
  /** 清障移出前的原货位主键（用于自动恢复原位任务） */
  originalLocationId: number | null
  originalLocationCode?: string | null
  /** 触发清障暂存的关联搬运任务 ID */
  stagedByTaskId: number | null
  stagedByTaskNo?: string | null
  batchNo: string
  inboundAt: string
}

/** 库存变动流水视图 DTO */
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
  /** 可选来源缓冲位编码 */
  fromBufferCode?: string | null
  toBufferId: number | null
  /** 可选目标缓冲位编码 */
  toBufferCode?: string | null
  orderNo: string | null
  occurredAt: string
}

/** 创建入/出库单明细行请求 */
export interface CreateOrderLineRequest {
  itemId: number
  quantity: number
}

/** 入库单明细行 DTO */
export interface InboundOrderLineDto {
  id: number
  itemId: number
  quantity: number
  targetLocationId: number | null
}

/** 入库单 DTO */
export interface InboundOrderDto {
  id: number
  orderNo: string
  status: InboundOrderStatus
  sourceConveyorId: string | null
  createdAt: string
  lines: InboundOrderLineDto[]
}

/** 创建入库单请求载荷 */
export interface CreateInboundOrderRequest {
  orderNo?: string | null
  sourceConveyorId?: string | null
  lines: CreateOrderLineRequest[]
}

/** 出库单明细行 DTO */
export interface OutboundOrderLineDto {
  id: number
  itemId: number
  quantity: number
  containerId: number | null
  sourceLocationId: number | null
  targetConveyorId: string | null
}

/** 出库单 DTO */
export interface OutboundOrderDto {
  id: number
  orderNo: string
  status: OutboundOrderStatus
  createdAt: string
  lines: OutboundOrderLineDto[]
}

/** 创建出库单请求载荷 */
export interface CreateOutboundOrderRequest {
  orderNo?: string | null
  lines: CreateOrderLineRequest[]
}

/** 移库单明细行 DTO（可选编码字段兼容未返回编码的场景） */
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

/** 移库单 DTO */
export interface MoveOrderDto {
  id: number
  orderNo: string
  status: MoveOrderStatus
  parentTaskId: number | null
  /** 可选关联主搬运任务编号 */
  parentTaskNo?: string | null
  createdAt: string
  lines: MoveOrderLineDto[]
}

/** 创建移库单请求载荷 */
export interface CreateMoveOrderRequest {
  containerId: number
  targetLocationId: number
}
