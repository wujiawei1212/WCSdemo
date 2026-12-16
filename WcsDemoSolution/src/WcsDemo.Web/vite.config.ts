import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

/** 后端 API 与 SignalR 代理目标地址（优先读取环境变量以适配容器/独立端口调试） */
const apiTarget = process.env.VITE_API_TARGET || 'http://localhost:5294'

/** Vite 构建与开发服务器配置（按三方库职责拆包并代理 REST/WebSocket 请求） */
export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    rollupOptions: {
      output: {
        // 将大体积三方依赖按功能域拆分为独立 chunk，避免单包过大影响首屏缓存复用
        manualChunks(id) {
          if (!id.includes('node_modules')) return undefined
          if (id.includes('echarts') || id.includes('zrender')) return 'echarts'
          if (id.includes('konva')) return 'konva'
          if (id.includes('@element-plus/icons-vue')) return 'element-plus-icons'
          if (id.includes('element-plus')) return 'element-plus'
          if (id.includes('@microsoft/signalr') || id.includes('axios')) return 'network'
          if (
            id.includes('vue-router') ||
            id.includes('pinia') ||
            id.includes('/vue/') ||
            id.includes('\\vue\\') ||
            id.includes('@vue/') ||
            id.includes('@vue\\')
          ) {
            return 'vue-vendor'
          }
          return undefined
        },
      },
    },
  },
  server: {
    host: '0.0.0.0',
    port: 5173,
    proxy: {
      '/api': {
        target: apiTarget,
        changeOrigin: true,
      },
      '/hubs': {
        target: apiTarget,
        changeOrigin: true,
        ws: true,
      },
    },
  },
})
