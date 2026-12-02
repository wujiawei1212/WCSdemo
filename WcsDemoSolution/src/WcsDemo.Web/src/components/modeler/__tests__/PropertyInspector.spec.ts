import { describe, it, expect, beforeEach } from 'vitest'
import { nextTick } from 'vue'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElInputNumber, ElOption, ElSelect, ElSlider } from 'element-plus'
import PropertyInspector from '@/components/modeler/PropertyInspector.vue'
import { useLayoutStore } from '@/stores/layout'

describe('PropertyInspector 属性面板', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('选中库位格时展示库位编码与四向联通编辑项', () => {
    const store = useLayoutStore()
    store.initFromTemplate()
    store.selectCell({ layer: 1, row: 2, column: 2 })

    const wrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    expect(wrapper.text()).toContain('R2-C02-L01')
    expect(wrapper.text()).toContain('北（上）')
    expect(wrapper.text()).toContain('东（右）')
  })

  it('选中穿梭车设备时展示端口、坐标与初始电量配置', () => {
    const store = useLayoutStore()
    store.initFromTemplate()
    store.selectDevice('SHUTTLE-01')

    const wrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    expect(wrapper.text()).toContain('设备属性')
    expect(wrapper.text()).toContain('初始电量')
    expect(wrapper.text()).toContain('删除设备')
  })

  it('编辑仓库名称输入框时保留输入值并在 change 后更新 store', async () => {
    const store = useLayoutStore()
    store.initFromTemplate()

    const wrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    const input = wrapper.get('input')
    await input.setValue('演示智能仓二期')
    await nextTick()
    expect((input.element as HTMLInputElement).value).toBe('演示智能仓二期')

    await input.trigger('change')
    await nextTick()
    expect(store.draft.warehouseName).toBe('演示智能仓二期')
  })

  it('编辑选中设备编号并在 change 后更新 store.selectedDeviceModel.deviceId', async () => {
    const store = useLayoutStore()
    store.initFromTemplate()
    store.selectDevice('SHUTTLE-01')

    const wrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    const deviceIdInput = wrapper.get('input')
    await deviceIdInput.setValue('SHUTTLE-99')
    await nextTick()
    expect((deviceIdInput.element as HTMLInputElement).value).toBe('SHUTTLE-99')

    await deviceIdInput.trigger('change')
    await nextTick()
    expect(store.selectedDeviceModel?.deviceId).toBe('SHUTTLE-99')
  })

  it('调整选中穿梭车初始电量滑块时同步更新 store.selectedDeviceModel.initialBattery', async () => {
    const store = useLayoutStore()
    store.initFromTemplate()
    store.selectDevice('SHUTTLE-01')

    const wrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    const slider = wrapper.getComponent(ElSlider)
    const sliderInput = slider.get('input')
    await sliderInput.setValue('45')
    await sliderInput.trigger('change')
    await nextTick()

    expect(slider.props('modelValue')).toBe(45)
    expect(store.selectedDeviceModel?.initialBattery).toBe(45)
  })

  it('通过 ElInputNumber 修改设备端口与缓冲位容量时更新 store', async () => {
    const store = useLayoutStore()
    store.initFromTemplate()
    store.selectDevice('SHUTTLE-01')

    const devWrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    const devNumbers = devWrapper.findAllComponents(ElInputNumber)
    expect(devNumbers.length).toBeGreaterThanOrEqual(4)
    devNumbers[0].vm.$emit('change', 5400, 5301)
    await nextTick()
    expect(store.selectedDeviceModel?.port).toBe(5400)

    store.paintCell(1, 2, 2, 'Buffer')
    store.selectCell({ layer: 1, row: 2, column: 2 })
    const bufWrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    const bufNumber = bufWrapper.getComponent(ElInputNumber)
    bufNumber.vm.$emit('change', 4, 1)
    await nextTick()
    const buf = store.draft.buffers.find((b) => b.layer === 1 && b.row === 2 && b.column === 2)
    expect(buf?.capacity).toBe(4)
  })

  it('在 change / update:modelValue 触发前清空选中项不会抛出 TypeError', () => {
    const store = useLayoutStore()
    store.initFromTemplate()
    store.selectDevice('SHUTTLE-01')

    const devWrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })
    const devNumbers = devWrapper.findAllComponents(ElInputNumber)

    store.selectDevice(null)
    expect(() => {
      devNumbers[0].vm.$emit('change', 5401, 5301)
      devNumbers[1].vm.$emit('change', 2, 1)
      devNumbers[2].vm.$emit('change', 2, 1)
      devNumbers[3].vm.$emit('change', 2, 1)
    }).not.toThrow()

    store.paintCell(1, 2, 2, 'Buffer')
    store.selectCell({ layer: 1, row: 2, column: 2 })

    const cellWrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })
    const kindSelect = cellWrapper.getComponent(ElSelect)
    const bufCapacityInput = cellWrapper.getComponent(ElInputNumber)

    store.selectCell(null)
    expect(() => {
      kindSelect.vm.$emit('update:modelValue', 'Aisle')
      bufCapacityInput.vm.$emit('change', 3, 1)
    }).not.toThrow()
  })

  it('切换至相同初始电量的另一台穿梭车时重置未提交的电量草稿', async () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })
    const shuttle2 = store.addDevice('Shuttle', 1, 2, 2)
    const s1 = store.draft.devices.find((d) => d.deviceId === 'SHUTTLE-01')!
    store.updateDevice(s1.deviceId, { initialBattery: 85 })
    store.updateDevice(shuttle2.deviceId, { initialBattery: 85 })
    store.selectDevice(s1.deviceId)

    const wrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    const slider = wrapper.getComponent(ElSlider)
    slider.vm.$emit('update:modelValue', 20)
    await nextTick()
    expect(slider.props('modelValue')).toBe(20)

    store.selectDevice(shuttle2.deviceId)
    await nextTick()
    expect(slider.props('modelValue')).toBe(85)
  })

  it('第 2 层网格禁用输送线格选项，选中 Conveyor 设备时固定展示第 1 层且禁止修改楼层', async () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })
    store.selectCell({ layer: 2, row: 3, column: 1 })

    const cellWrapper = mount(PropertyInspector, {
      props: { readOnly: false },
      global: { plugins: [ElementPlus] },
    })

    const l2ConveyorOption = cellWrapper
      .findAllComponents(ElOption)
      .find((opt) => opt.props('value') === 'Conveyor')
    expect(l2ConveyorOption).toBeDefined()
    expect(l2ConveyorOption!.props('disabled')).toBe(true)

    store.selectCell({ layer: 1, row: 3, column: 1 })
    await nextTick()
    const l1ConveyorOption = cellWrapper
      .findAllComponents(ElOption)
      .find((opt) => opt.props('value') === 'Conveyor')
    expect(l1ConveyorOption!.props('disabled')).toBe(false)

    store.selectDevice('CONVEYOR-01')
    await nextTick()
    expect(cellWrapper.get('[data-testid="conveyor-fixed-layer"]').text()).toBe('第 1 层（固定）')
    // Conveyor 仅保留 端口/排/列 三个 ElInputNumber，不提供楼层修改器
    expect(cellWrapper.findAllComponents(ElInputNumber)).toHaveLength(3)
  })
})
