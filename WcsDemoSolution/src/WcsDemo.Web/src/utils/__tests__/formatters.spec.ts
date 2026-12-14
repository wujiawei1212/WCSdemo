import { describe, it, expect } from 'vitest'
import {
  formatBeijingDateTimeChinese,
  formatCoord,
  formatDateTime,
  formatDeviceLocation,
  isBeijingToday,
  parseReservationResourceKey,
  getTaskTypeLabel,
  getDeviceStateMeta,
  toBeijingIsoString,
  TASK_STATUS_META,
  TASK_EVENT_TYPE_META,
} from '@/utils/formatters'

describe('formatters 通用格式化与预约资源解析', () => {
  it('formatCoord 与 formatDeviceLocation 正确格式化网格与轿厢位置', () => {
    expect(formatCoord(1, 3, 2)).toBe('R1-C03-L2')
    expect(formatCoord(null, 3, 2)).toBe('--')
    expect(
      formatDeviceLocation({
        kind: 'Shuttle',
        row: 1,
        column: 3,
        layer: 2,
        inHoist: false,
        hoistId: null,
      }),
    ).toBe('R1-C03-L2')
    expect(
      formatDeviceLocation({
        kind: 'Shuttle',
        row: 1,
        column: 2,
        layer: 2,
        inHoist: true,
        hoistId: 'LIFT-01',
      }),
    ).toBe('轿厢(LIFT-01) · L2')
    expect(
      formatDeviceLocation({
        kind: 'Lift',
        row: 2,
        column: 1,
        layer: 3,
        inHoist: false,
        hoistId: null,
      }),
    ).toBe('轿厢当前第 3 层')
  })

  it('parseReservationResourceKey 能解析 7 类空间预约资源键（含多桩三参数与输送线口）', () => {
    expect(parseReservationResourceKey('Cell(2,1,4)')).toEqual({
      type: 'Cell',
      layer: 2,
      row: 1,
      column: 4,
    })
    expect(parseReservationResourceKey('Buffer(1,3,2)')).toEqual({
      type: 'Buffer',
      layer: 1,
      row: 3,
      column: 2,
    })
    expect(parseReservationResourceKey('ChargingStation(1,3,5)')).toEqual({
      type: 'ChargingStation',
      layer: 1,
      row: 3,
      column: 5,
    })
    expect(parseReservationResourceKey('ChargingStation(2)')).toEqual({
      type: 'ChargingStation',
      layer: 2,
    })
    expect(parseReservationResourceKey('ConveyorPort(CONVEYOR-01)')).toEqual({
      type: 'ConveyorPort',
      deviceId: 'CONVEYOR-01',
    })
    expect(parseReservationResourceKey('HoistAccess(LIFT-01,2)')).toEqual({
      type: 'HoistAccess',
      hoistId: 'LIFT-01',
      layer: 2,
    })
    expect(parseReservationResourceKey('HoistCabin(LIFT-01)')).toEqual({
      type: 'HoistCabin',
      hoistId: 'LIFT-01',
    })
    expect(parseReservationResourceKey('HoistShaft(LIFT-02)')).toEqual({
      type: 'HoistShaft',
      hoistId: 'LIFT-02',
    })
    expect(parseReservationResourceKey('Unknown(x)')).toBeNull()
  })

  it('formatDateTime 与枚举映射返回友好中文文本（含 WaitingPickup、IdleCharge 与 Cancelled）', () => {
    expect(formatDateTime(null)).toBe('--')
    expect(formatDateTime('2026-11-30T12:34:56Z')).toBe('2026-11-30 20:34:56')
    expect(formatDateTime('2026-12-08T23:34:56+08:00')).toBe('2026-12-08 23:34:56')
    expect(formatDateTime('2026-12-08T23:34:56')).toBe('2026-12-08 23:34:56')
    expect(formatBeijingDateTimeChinese('2026-12-08T15:34:56Z')).toBe('2026年12月08日 23:34:56')
    expect(
      isBeijingToday('2026-12-07T16:30:00Z', new Date('2026-12-08T02:00:00+08:00')),
    ).toBe(true)
    expect(
      isBeijingToday('2026-12-07T15:59:59Z', new Date('2026-12-08T02:00:00+08:00')),
    ).toBe(false)
    expect(toBeijingIsoString(new Date('2026-12-08T15:34:56.789Z'))).toBe(
      '2026-12-08T23:34:56.789+08:00',
    )
    expect(getTaskTypeLabel('Clearance')).toBe('清障移库')
    expect(getTaskTypeLabel('Restore')).toBe('恢复原位')
    expect(getTaskTypeLabel('IdleCharge')).toBe('闲时补电')
    expect(getTaskTypeLabel('LeaveConveyor')).toBe('驶离输送线')
    expect(getTaskTypeLabel('Yield')).toBe('空闲让道')
    expect(getDeviceStateMeta('Fault')).toEqual({ label: '故障', type: 'danger' })
    expect(TASK_STATUS_META.WaitingPickup).toEqual({ label: '待确认搬离', type: 'warning' })
    expect(TASK_STATUS_META.Cancelled).toEqual({ label: '已取消', type: 'info' })
    expect(TASK_EVENT_TYPE_META.WaitingPickup).toEqual({ label: '等待人工搬离', type: 'warning' })
  })
})
