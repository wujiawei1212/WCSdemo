import { createApp } from 'vue'
import { createPinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import zhCn from 'element-plus/es/locale/lang/zh-cn'
import 'element-plus/dist/index.css'
import './styles/main.css'
import App from './App.vue'
import router from './router'
import { configureHttpAuth } from './api/http'
import { disconnectRealtime } from './composables/useRealtime'
import { useAuthStore } from './stores/auth'
import { useDeviceStore } from './stores/devices'

const app = createApp(App)
const pinia = createPinia()

app.use(pinia)
app.use(router)
app.use(ElementPlus, { locale: zhCn })

// 在路由守卫与请求发起前注入全局认证回调，避免 http 模块直接耦合 Pinia/Router 导致循环依赖
const authStore = useAuthStore(pinia)
configureHttpAuth({
  getToken: () => authStore.token,
  onUnauthorized: () => {
    // Token 失效时同步清理认证态、设备实时订阅与 SignalR 单例连接，防止跨账号残留
    authStore.logout()
    useDeviceStore(pinia).reset()
    void disconnectRealtime()
    if (router.currentRoute.value.matched.length > 0 && router.currentRoute.value.name !== 'Login') {
      void router.push({
        name: 'Login',
        query: { redirect: router.currentRoute.value.fullPath },
      })
    }
  },
  onForbidden: (message: string) => {
    ElMessage.warning(message || '当前账号无权执行该操作')
  },
})

app.mount('#app')
