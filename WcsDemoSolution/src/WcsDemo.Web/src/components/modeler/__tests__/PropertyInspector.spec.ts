import { describe, it, expect, beforeEach } from 'vitest'
import { nextTick } from 'vue'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus, { ElSlider } from 'element-plus'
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
})
