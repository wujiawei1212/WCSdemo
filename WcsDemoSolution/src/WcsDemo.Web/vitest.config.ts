import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vitest/config'
import vue from '@vitejs/plugin-vue'

/** Vitest 单元测试配置（基于 jsdom 模拟浏览器环境并显式指向 Konva Node/浏览器入口） */
export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
      // 避免 Vitest 在 jsdom 下误解析 konva 的 canvas Node 后端入口
      konva: fileURLToPath(new URL('./node_modules/konva/lib/index.js', import.meta.url)),
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    include: ['src/**/__tests__/**/*.spec.ts'],
  },
})
