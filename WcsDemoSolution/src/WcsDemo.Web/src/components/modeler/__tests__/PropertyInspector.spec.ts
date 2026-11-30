import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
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
})
