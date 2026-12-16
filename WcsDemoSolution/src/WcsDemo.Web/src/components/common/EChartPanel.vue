<script setup lang="ts">
/**
 * 通用 ECharts 图表容器组件。
 * 按需注册柱状图/折线图/饼图及基础交互组件，在容器尺寸变化时通过 ResizeObserver 自动重算尺寸，
 * 并在组件卸载前断开观察器与销毁图表实例，防止内存泄漏。
 */
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import * as echarts from 'echarts/core'
import type { ECharts, EChartsCoreOption } from 'echarts/core'
import { BarChart, LineChart, PieChart } from 'echarts/charts'
import { GridComponent, LegendComponent, TooltipComponent } from 'echarts/components'
import { CanvasRenderer } from 'echarts/renderers'

echarts.use([BarChart, LineChart, PieChart, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer])

const props = withDefaults(
  defineProps<{
    /** ECharts 图表配置项（深度监听变更并以 notMerge 模式全量重绘） */
    option: EChartsCoreOption
    /** 图表容器高度，默认 '260px' */
    height?: string
  }>(),
  {
    height: '260px',
  },
)

const containerRef = ref<HTMLDivElement | null>(null)
let chart: ECharts | null = null
let resizeObserver: ResizeObserver | null = null

/** 探测当前运行环境是否支持 Canvas 2D（在 jsdom 等无真实绘制上下文的单测环境下跳过 ECharts 初始化） */
function supportsCanvas2d(): boolean {
  try {
    const canvas = document.createElement('canvas')
    return Boolean(canvas.getContext && canvas.getContext('2d'))
  } catch {
    return false
  }
}

/** 使用 notMerge 模式更新配置，避免序列增减或切换数据集时残留旧系列图形 */
function renderChart(): void {
  if (!chart) return
  chart.setOption(props.option, { notMerge: true })
}

onMounted(() => {
  const el = containerRef.value
  if (!el || !supportsCanvas2d()) return
  chart = echarts.init(el)
  renderChart()

  // 监听父容器宽高变化（如侧边栏折叠或窗口缩放），保持图表与容器同步适配
  if (typeof ResizeObserver !== 'undefined') {
    resizeObserver = new ResizeObserver(() => {
      chart?.resize()
    })
    resizeObserver.observe(el)
  }
})

watch(
  () => props.option,
  () => renderChart(),
  { deep: true },
)

onBeforeUnmount(() => {
  // 卸载前清理 ResizeObserver 与 ECharts 实例，避免游离 DOM 引用导致内存泄漏
  resizeObserver?.disconnect()
  resizeObserver = null
  chart?.dispose()
  chart = null
})
</script>

<template>
  <div ref="containerRef" class="echart-box" :style="{ height }" />
</template>

<style scoped>
.echart-box {
  width: 100%;
}
</style>
