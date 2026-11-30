import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import App from '@/App.vue'

describe('脚手架冒烟测试', () => {
  it('能正确挂载根组件', () => {
    const wrapper = mount(App)
    expect(wrapper.text()).toContain('WCS + WMS')
  })
})
