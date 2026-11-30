# 阶段 6：前端脚手架 + 登录 + 仓库建模器画布实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在 `WcsDemoSolution/src/WcsDemo.Web` 搭建完整的 Vue 3 + Vite + TypeScript + Element Plus + Pinia + Konva.js 前端工程，交付 JWT 登录与 RBAC 路由守卫、SignalR 基础实时连接组合式函数、应用导航壳层、建模/监控双模式复用的 2D Konva 网格画布组件，以及支持网格类型/四向联通绘制、批量填充、橡皮擦、联通线工具、多提升机与穿梭车/输送线拖拽、属性精确编辑、实时拓扑校验与版本发布/回滚的仓库建模器页面。

**Architecture:**
- 前端工程独立位于 `WcsDemoSolution/src/WcsDemo.Web`，严格遵循设计文档 8.2 目录约定（`src/api`、`src/stores`、`src/views`、`src/components`、`src/composables`、`src/types`、`src/utils`）；本地开发通过 Vite 代理 `/api` 与 `/hubs`（含 WebSocket）到 `http://localhost:5294`，与阶段 8 Nginx 生产反代路径完全一致，后端代码零改动。
- 严格对齐 `WcsDemoWebApi` 的 JSON 契约：`PropertyNamingPolicy = CamelCase` + `JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)`。特别是 `[Flags] GridDirection` 在网络传输层以逗号分隔的 PascalCase 枚举名字符串（如 `"East, West"`、`"None"`）收发，前端通过 `src/utils/connectivityCodec.ts` 在边缘层完成字符串 ↔ 位掩码（`North=1, East=2, South=4, West=8`）双向转换，内部编辑与校验统一使用位掩码运算。
- 画布组件 `src/components/warehouse-canvas/` 直接封装 `konva`（不引入额外的 `vue-konva` 包装层），拆分为纯坐标几何计算（`geometry.ts`，可在 Node/jsdom 下零原生 canvas 依赖单测）、Konva 渲染引擎（`renderer.ts`）与 Vue 包装组件（`WarehouseCanvas.vue`），从接口层即同时支持 `mode="editor"`（阶段 6 建模器）与 `mode="monitor"`（阶段 7 实时监控大屏叠加库位色块、设备电量环、载货标识、轿厢位置与预约路径调试开关）。
- 前端校验引擎 `src/utils/layoutValidator.ts` 完整镜像后端 `WmsLayoutValidator.cs` 全部 11 类规则（网格全覆盖、联通双向对称与越界、每层恰好 1 个充电桩、特殊格至少 1 向联通、桩/缓冲位编码容量唯一、设备编号与端口唯一及电量范围、提升机 ↔ 全层井道口一一对应、空车视角从井道口到全部库位的 BFS 可达性），在发布前提供实时画布高亮与可点击定位诊断。

**Tech Stack:** Node.js `18.15.0` / npm `9.5.0`、Vue `3.5`、Vite `5.4`、TypeScript `5.6`、Element Plus `2.8`、`@element-plus/icons-vue` `2.3`、Pinia `2.2`、Vue Router `4.4`、Axios `1.7`、Konva `9.3`、`@microsoft/signalr` `8.0`、Vitest `2.1`、`@vue/test-utils` `2.4`、jsdom `25.0`、ESLint `8.57`。

**Spec:** `WcsDemoSolution/docs/superpowers/specs/2026-11-23-wcs-wms-design.md`（重点 2、3、5.3、5.8.1、6.1–6.3、8.1–8.4、9、11）

## Global Constraints

- 前端工程根目录固定为 `WcsDemoSolution/src/WcsDemo.Web`；本阶段**不修改任何 `.NET` 后端代码与数据库迁移**，确保后端既有 443 个测试零回归。
- 本机运行环境为 **Node.js `v18.15.0` + npm `9.5.0`**（未安装 `pnpm`）：
  - 统一使用 `npm` 管理依赖与脚本，禁止引入仅支持 Node 20+ 的包版本（锁定 `vite@^5.4.11`、`vitest@^2.1.8`、`eslint@^8.57.1`、`jsdom@^25.0.1`）。
  - Windows 沙箱下若 `npm install` 因无网络或 `EPERM: mkdir` 失败，遵循沙箱规则按需使用 `BypassSandbox: true` 安装依赖；`npm run typecheck` / `npm run lint` / `npm run test:run` / `npm run build` 优先在沙箱内执行。
- PowerShell 5.1 语法约束：**严禁使用 `&&`**，串联命令使用 `; if ($LASTEXITCODE -eq 0) { ... }`。
- 后端 API 契约约束：
  - 所有业务 REST 接口前缀 `/api/v1/...`，正常响应统一包装为 `{ success: boolean, data: T | null, message: string | null }`；错误统一返回 RFC 7807 `ProblemDetails`（`{ status, title, detail, instance, traceId }`）。
  - 枚举序列化为 PascalCase 字符串，**禁止传整数**：`GridCellKind` 取 `"Location" | "Aisle" | "ChargingStation" | "Buffer" | "HoistAccess"`；`DeviceKind` 取 `"Shuttle" | "Conveyor" | "Lift"`；`GridDirection` 必须为 `"None"` 或 `"North, East, South, West"` 逗号分隔子集。
  - RBAC 角色固定为 `"Admin" | "Operator" | "Viewer"`；布局读取需 `Viewer` 及以上，布局发布与回滚仅 `Admin` 可操作；仓库尚未发布过布局时 `GET /api/v1/layouts/current` 返回 `404`，前端必须优雅降级为模板创建引导。
  - 默认演示管理员账号：`admin` / `Admin@123`。
- 文档、界面文案、代码注释与 Git 提交信息统一使用中文；日期格式 `YYYY年MM月DD日`。

---

## 本阶段范围与架构裁决

### 纳入范围
1. **工程脚手架与质量门禁**：Vite 5 + Vue 3 + TypeScript 严格模式 + Element Plus + Pinia + Vue Router + Axios + Konva + SignalR + Vitest + ESLint；开发代理 `/api` 与 `/hubs`。
2. **契约类型与 HTTP 拦截器**：统一解包 `ApiResponse<T>`、提取 `ProblemDetails.detail`、自动注入 Bearer JWT、401 自动登出跳转登录页、403 权限提示；`GridDirection` 字符串 ↔ 位掩码编解码。
3. **认证、RBAC 守卫与实时连接**：`useAuthStore` + `useAuth` + 路由守卫（按 Spec 8.1 注册全部 5 组导航路由，阶段 7 页面先挂占位页）；`useRealtime` 封装 SignalR `/hubs/monitor` 自动重连与全部 8 类事件类型定义（供阶段 6 监听 `LayoutPublished` 与阶段 7 直接复用）。
4. **可复用 2D Konva 仓库画布（`warehouse-canvas`）**：
   - 支持网格渲染（5 类格色块与图标徽标）、四向联通通道绘制（对称通道实线、不对称/越界高亮告警）、多类型设备绘制（穿梭车含电量环与载货/在轿厢占位、提升机井道/轿厢徽标、输送线图标）、缩放/平移/适应画布。
   - 预留阶段 7 实时叠加层 Props（库位状态色块、实时设备位置与动画态、空间预约格调试层），阶段 7 无需重写画布核心。
5. **仓库建模器（`LayoutModelerView`）**：
   - 工具栏：选择、5 类网格画笔（点击与拖拽连续绘制）、框选批量填充、橡皮擦、联通线工具（点击相邻格公共边或跨格拖拽切换双向联通）、撤销/重做（最多 50 步）、层切换、复制本层到其他层、尺寸调整、一键生成标准演示模板。
   - 设备面板：拖入或一键添加四向穿梭车（端口 `5101+`）、提升机（端口 `5301+`，自动跨全部层同步 `HoistAccess` 井道口格）、输送线（端口 `5201+`）；画布内直接拖拽移动设备。
   - 属性面板：精确微调网格类型、N/E/S/W 联通复选框（支持自动同步邻格开关）、充电桩编号、缓冲位编号与容量、设备编号/端口/坐标/初始电量。
   - 实时校验面板：全量镜像 `WmsLayoutValidator`，画布红框标注不可达库位与错误格，点击问题项自动切层并选中目标。
   - 版本管理抽屉：查看历史版本、加载历史版本到画布预览、管理员回滚版本（含二次确认）与发布新版本（展示 409 空仓约束提示）。

### 明确延后项（留待阶段 7 / 8）
- 仪表盘图表（ECharts）、实时监控大屏动画与交互、出入库/移库/库存业务页、任务中心与清障时间线、设备管理与充电/仿真参数弹窗、用户/角色/操作日志管理页 → **阶段 7**。
- Dockerfile / Nginx 配置 / Docker Compose / GitHub Actions CI → **阶段 8**。

### 关键防坑裁决
1. **不引入 `vue-konva`，直接封装 `konva`**：避免 Vue 3 / Konva 版本耦合与大量网格节点的响应式开销；将几何命中计算抽离到纯 TypeScript 模块 `geometry.ts`，使 Vitest 单测无需安装 Windows 原生 `canvas` C++ 编译依赖即可 100% 覆盖交互逻辑。
2. **`Lift` 与 `HoistAccess` 联动同步**：`WmsLayoutValidator` 强约束每台 `Lift` 在仓库每一层对应 `(row, column)` 必须为 `HoistAccess` 且一一对应。建模器在新增/拖拽/修改坐标/删除 `Lift` 时自动跨全层维护 `HoistAccess` 格及对称联通，极大降低人工逐层对齐出错概率；若用户手动涂改井道口，校验器立即标红提示。
3. **Element Plus 国际化**：`main.ts` 显式传入 `zhCn` 语言包，确保分页、弹窗、空状态等组件默认全中文。
4. **未发布布局 404 优雅降级**：全新空数据库首次进入建模器时 `GET /api/v1/layouts/current` 返回 404；`useLayoutStore.loadCurrentLayout()` 捕获 404 后不报致命错误，自动初始化标准 3×4×2 演示模板（双提升机、双穿梭车、单输送线、每层 1 桩 + 缓冲位）并展示引导横幅，用户可直接微调并点击发布。

---

## 文件结构

**新增（`WcsDemoSolution/src/WcsDemo.Web/`）**
- 工程配置：`package.json`、`vite.config.ts`、`vitest.config.ts`、`tsconfig.json`、`tsconfig.app.json`、`tsconfig.node.json`、`.eslintrc.cjs`、`.gitignore`、`index.html`、`src/env.d.ts`、`src/styles/main.css`
- 入口：`src/main.ts`、`src/App.vue`
- 类型：`src/types/api.ts`、`src/types/auth.ts`、`src/types/layout.ts`、`src/types/realtime.ts`
- 工具：`src/utils/connectivityCodec.ts`、`src/utils/layoutValidator.ts`、`src/utils/layoutTemplates.ts`
- API：`src/api/http.ts`、`src/api/auth.ts`、`src/api/layouts.ts`
- 状态：`src/stores/auth.ts`、`src/stores/layout.ts`
- 组合式函数：`src/composables/useAuth.ts`、`src/composables/useRealtime.ts`
- 路由：`src/router/index.ts`
- 公共布局组件：`src/components/layout/AppShell.vue`
- 可复用 2D 画布组件：`src/components/warehouse-canvas/types.ts`、`src/components/warehouse-canvas/geometry.ts`、`src/components/warehouse-canvas/renderer.ts`、`src/components/warehouse-canvas/WarehouseCanvas.vue`
- 建模器子组件：`src/components/modeler/ModelerToolbar.vue`、`src/components/modeler/DevicePalette.vue`、`src/components/modeler/PropertyInspector.vue`、`src/components/modeler/ValidationPanel.vue`、`src/components/modeler/VersionHistoryDrawer.vue`
- 视图页面：`src/views/LoginView.vue`、`src/views/LayoutModelerView.vue`、`src/views/PlaceholderView.vue`、`src/views/ForbiddenView.vue`
- 自动化测试：
  - `src/__tests__/smoke.spec.ts`
  - `src/utils/__tests__/connectivityCodec.spec.ts`
  - `src/utils/__tests__/layoutValidator.spec.ts`
  - `src/utils/__tests__/layoutTemplates.spec.ts`
  - `src/api/__tests__/http.spec.ts`
  - `src/api/__tests__/layouts.spec.ts`
  - `src/stores/__tests__/auth.spec.ts`
  - `src/stores/__tests__/layout.spec.ts`
  - `src/composables/__tests__/useRealtime.spec.ts`
  - `src/router/__tests__/guards.spec.ts`
  - `src/views/__tests__/LoginView.spec.ts`
  - `src/views/__tests__/LayoutModelerView.spec.ts`
  - `src/components/layout/__tests__/AppShell.spec.ts`
  - `src/components/warehouse-canvas/__tests__/geometry.spec.ts`
  - `src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts`
  - `src/components/modeler/__tests__/PropertyInspector.spec.ts`

---

### Task 1: 前端工程脚手架、构建与测试基础配置

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/package.json`
- Create: `WcsDemoSolution/src/WcsDemo.Web/vite.config.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/vitest.config.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/tsconfig.json`
- Create: `WcsDemoSolution/src/WcsDemo.Web/tsconfig.app.json`
- Create: `WcsDemoSolution/src/WcsDemo.Web/tsconfig.node.json`
- Create: `WcsDemoSolution/src/WcsDemo.Web/.eslintrc.cjs`
- Create: `WcsDemoSolution/src/WcsDemo.Web/.gitignore`
- Create: `WcsDemoSolution/src/WcsDemo.Web/index.html`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/env.d.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/styles/main.css`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/App.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/main.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/__tests__/smoke.spec.ts`

**Interfaces:**
- Consumes: 无（基础工程脚手架）
- Produces:
  - 路径别名 `@/*` → `src/*`
  - npm 脚本：`dev`、`build`、`typecheck`、`lint`、`test`、`test:run`
  - Vite 代理：`/api` → `http://localhost:5294`，`/hubs` → `http://localhost:5294`（`ws: true`）

- [ ] **Step 1: 创建 `package.json`、`vite.config.ts`、`vitest.config.ts` 与 `.gitignore`**

在 `WcsDemoSolution/src/WcsDemo.Web/package.json` 写入：

```json
{
  "name": "wcs-demo-web",
  "version": "0.1.0",
  "private": true,
  "type": "module",
  "scripts": {
    "dev": "vite --port 5173",
    "build": "vue-tsc -b && vite build",
    "preview": "vite preview --port 4173",
    "typecheck": "vue-tsc -b --noEmit",
    "lint": "eslint \"src/**/*.{ts,tsx,vue}\"",
    "test": "vitest",
    "test:run": "vitest run"
  },
  "dependencies": {
    "@element-plus/icons-vue": "^2.3.1",
    "@microsoft/signalr": "^8.0.7",
    "axios": "^1.7.9",
    "element-plus": "^2.8.8",
    "konva": "^9.3.16",
    "pinia": "^2.2.6",
    "vue": "^3.5.13",
    "vue-router": "^4.4.5"
  },
  "devDependencies": {
    "@types/node": "^20.17.10",
    "@typescript-eslint/eslint-plugin": "^7.18.0",
    "@typescript-eslint/parser": "^7.18.0",
    "@vitejs/plugin-vue": "^5.2.1",
    "@vue/test-utils": "^2.4.6",
    "eslint": "^8.57.1",
    "eslint-plugin-vue": "^9.32.0",
    "jsdom": "^25.0.1",
    "typescript": "^5.6.3",
    "vite": "^5.4.11",
    "vitest": "^2.1.8",
    "vue-eslint-parser": "^9.4.3",
    "vue-tsc": "^2.1.10"
  }
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/vite.config.ts` 写入：

```ts
import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

const apiTarget = process.env.VITE_API_TARGET || 'http://localhost:5294'

export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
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
```

在 `WcsDemoSolution/src/WcsDemo.Web/vitest.config.ts` 写入：

```ts
import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vitest/config'
import vue from '@vitejs/plugin-vue'

export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    include: ['src/**/__tests__/**/*.spec.ts'],
  },
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/.gitignore` 写入：

```gitignore
node_modules/
dist/
*.local
.env.*.local
coverage/
```

- [ ] **Step 2: 创建 TypeScript、ESLint、HTML、样式与入口骨架文件**

在 `WcsDemoSolution/src/WcsDemo.Web/tsconfig.json` 写入：

```json
{
  "files": [],
  "references": [
    { "path": "./tsconfig.app.json" },
    { "path": "./tsconfig.node.json" }
  ]
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/tsconfig.app.json` 写入：

```json
{
  "compilerOptions": {
    "target": "ES2022",
    "useDefineForClassFields": true,
    "module": "ESNext",
    "lib": ["ES2022", "DOM", "DOM.Iterable"],
    "skipLibCheck": true,
    "moduleResolution": "bundler",
    "allowImportingTsExtensions": true,
    "resolveJsonModule": true,
    "isolatedModules": true,
    "moduleDetection": "force",
    "noEmit": true,
    "jsx": "preserve",
    "strict": true,
    "noUnusedLocals": true,
    "noUnusedParameters": true,
    "noFallthroughCasesInSwitch": true,
    "composite": true,
    "baseUrl": ".",
    "paths": {
      "@/*": ["src/*"]
    },
    "types": ["vitest/globals"]
  },
  "include": ["src/**/*.ts", "src/**/*.d.ts", "src/**/*.vue"]
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/tsconfig.node.json` 写入：

```json
{
  "compilerOptions": {
    "target": "ES2022",
    "lib": ["ES2023"],
    "module": "ESNext",
    "skipLibCheck": true,
    "moduleResolution": "bundler",
    "allowImportingTsExtensions": true,
    "isolatedModules": true,
    "moduleDetection": "force",
    "noEmit": true,
    "strict": true,
    "composite": true,
    "types": ["node"]
  },
  "include": ["vite.config.ts", "vitest.config.ts"]
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/.eslintrc.cjs` 写入：

```cjs
module.exports = {
  root: true,
  env: {
    browser: true,
    es2022: true,
    node: true,
  },
  parser: 'vue-eslint-parser',
  parserOptions: {
    parser: '@typescript-eslint/parser',
    ecmaVersion: 2022,
    sourceType: 'module',
  },
  plugins: ['@typescript-eslint', 'vue'],
  extends: [
    'eslint:recommended',
    'plugin:@typescript-eslint/recommended',
    'plugin:vue/vue3-recommended',
  ],
  rules: {
    'vue/multi-word-component-names': 'off',
    'vue/max-attributes-per-line': 'off',
    'vue/singleline-html-element-content-newline': 'off',
    'vue/html-self-closing': 'off',
    '@typescript-eslint/no-unused-vars': ['error', { argsIgnorePattern: '^_' }],
  },
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/index.html` 写入：

```html
<!doctype html>
<html lang="zh-CN">
  <head>
    <meta charset="UTF-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>WCS + WMS 智能立库控制台</title>
  </head>
  <body>
    <div id="app"></div>
    <script type="module" src="/src/main.ts"></script>
  </body>
</html>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/env.d.ts` 写入：

```ts
/// <reference types="vite/client" />
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/styles/main.css` 写入：

```css
:root {
  --wcs-bg: #f3f5f9;
  --wcs-surface: #ffffff;
  --wcs-sidebar-bg: #111827;
  --wcs-sidebar-text: #d1d5db;
  --wcs-border: #e5e7eb;
  --wcs-primary: #2563eb;
  --wcs-text: #111827;
  --wcs-text-muted: #6b7280;
}

* {
  box-sizing: border-box;
}

html,
body,
#app {
  margin: 0;
  padding: 0;
  width: 100%;
  height: 100%;
  font-family:
    'Inter',
    -apple-system,
    BlinkMacSystemFont,
    'Segoe UI',
    'PingFang SC',
    'Microsoft YaHei',
    sans-serif;
  background-color: var(--wcs-bg);
  color: var(--wcs-text);
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/App.vue` 写入：

```vue
<template>
  <div class="wcs-root">WCS + WMS 前端初始化</div>
</template>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/main.ts` 写入：

```ts
import { createApp } from 'vue'
import { createPinia } from 'pinia'
import ElementPlus from 'element-plus'
import zhCn from 'element-plus/es/locale/lang/zh-cn'
import 'element-plus/dist/index.css'
import './styles/main.css'
import App from './App.vue'

const app = createApp(App)
app.use(createPinia())
app.use(ElementPlus, { locale: zhCn })
app.mount('#app')
```

- [ ] **Step 3: 编写脚手架冒烟测试**

在 `WcsDemoSolution/src/WcsDemo.Web/src/__tests__/smoke.spec.ts` 写入：

```ts
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import App from '@/App.vue'

describe('脚手架冒烟测试', () => {
  it('能正确挂载根组件', () => {
    const wrapper = mount(App)
    expect(wrapper.text()).toContain('WCS + WMS')
  })
})
```

- [ ] **Step 4: 安装依赖并执行校验（typecheck / lint / test / build）**

Run（在 `WcsDemoSolution/src/WcsDemo.Web` 目录执行，`npm install` 需要网络时使用 `BypassSandbox: true`）：

```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm install
```

随后运行校验：

```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test:run }; if ($LASTEXITCODE -eq 0) { npm run build }
```

Expected: `typecheck` 0 错误、`lint` 0 错误、`test:run` 1 passed、`build` 生成 `dist/` 无报错。

- [ ] **Step 5: 提交 Task 1**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web
git commit -m "feat(web): 初始化 Vue 3 + Vite + TS + Element Plus + Konva 前端脚手架"
```

---
### Task 2: 前后端共享类型、联通方向编解码与 HTTP 客户端层

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/types/api.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/types/auth.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/utils/connectivityCodec.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/http.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/auth.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/api/layouts.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/connectivityCodec.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/http.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/layouts.spec.ts`

**Interfaces:**
- Consumes: Task 1 工程配置（`@/*`、`axios`、`vitest`）
- Produces:
  - `ApiError`、`ApiResponse<T>`、`ProblemDetails`
  - `UserRole`、`LoginRequest`、`LoginResponse`、`CurrentUser`
  - `GridCellKind`、`DeviceKind`、`LayoutCellModel`、`LayoutDraftModel`、`PublishedLayoutModel`、`LayoutVersionSummary`
  - `MonitorEventMap`（全部 8 个 SignalR 事件载荷类型）
  - `GRID_DIR`、`parseGridDirection(raw)`、`formatGridDirection(mask)`、`oppositeDirection(dir)`、`directionDelta(dir)`、`clampConnectivityToBounds(mask, row, col, rows, cols)`、`defaultConnectivityForKind(kind, row, col, rows, cols)`、`formatLocationCode(row, col, layer)`
  - `httpClient`、`configureHttpAuth(hooks)`、`unwrapData<T>(promise)`
  - `loginApi`、`getCurrentUserApi`、`getCurrentLayoutApi`、`listLayoutVersionsApi`、`getLayoutVersionApi`、`publishLayoutApi`、`rollbackLayoutApi`、`toLayoutDraftDto`、`fromPublishedLayoutDto`

- [ ] **Step 1: 编写失败的单元测试（联通编解码 + HTTP 拦截器 + 布局 API 序列化）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/connectivityCodec.spec.ts` 写入：

```ts
import { describe, it, expect } from 'vitest'
import {
  GRID_DIR,
  parseGridDirection,
  formatGridDirection,
  oppositeDirection,
  clampConnectivityToBounds,
  defaultConnectivityForKind,
  formatLocationCode,
} from '@/utils/connectivityCodec'

describe('connectivityCodec 联通方向编解码', () => {
  it('能正确将位掩码格式化为后端可解析的逗号分隔 PascalCase 字符串', () => {
    expect(formatGridDirection(GRID_DIR.None)).toBe('None')
    expect(formatGridDirection(GRID_DIR.East | GRID_DIR.West)).toBe('East, West')
    expect(
      formatGridDirection(GRID_DIR.North | GRID_DIR.East | GRID_DIR.South | GRID_DIR.West),
    ).toBe('North, East, South, West')
  })

  it('能解析字符串、数组与数值掩码为标准四向位掩码', () => {
    expect(parseGridDirection('None')).toBe(0)
    expect(parseGridDirection('East, West')).toBe(GRID_DIR.East | GRID_DIR.West)
    expect(parseGridDirection('west,NORTH')).toBe(GRID_DIR.North | GRID_DIR.West)
    expect(parseGridDirection(['North', 'South'])).toBe(GRID_DIR.North | GRID_DIR.South)
    expect(parseGridDirection(15)).toBe(15)
  })

  it('oppositeDirection 返回正确的反方向', () => {
    expect(oppositeDirection(GRID_DIR.North)).toBe(GRID_DIR.South)
    expect(oppositeDirection(GRID_DIR.East)).toBe(GRID_DIR.West)
    expect(oppositeDirection(GRID_DIR.South)).toBe(GRID_DIR.North)
    expect(oppositeDirection(GRID_DIR.West)).toBe(GRID_DIR.East)
  })

  it('clampConnectivityToBounds 会裁剪指向网格外部的方向', () => {
    const all = GRID_DIR.North | GRID_DIR.East | GRID_DIR.South | GRID_DIR.West
    expect(clampConnectivityToBounds(all, 1, 1, 3, 4)).toBe(GRID_DIR.East | GRID_DIR.South)
    expect(clampConnectivityToBounds(all, 3, 4, 3, 4)).toBe(GRID_DIR.North | GRID_DIR.West)
    expect(clampConnectivityToBounds(all, 2, 2, 3, 4)).toBe(all)
  })

  it('defaultConnectivityForKind 对库位默认左右通、过道与特殊格默认四向通并裁边', () => {
    expect(defaultConnectivityForKind('Location', 2, 2, 3, 4)).toBe(GRID_DIR.East | GRID_DIR.West)
    expect(defaultConnectivityForKind('Location', 2, 1, 3, 4)).toBe(GRID_DIR.East)
    expect(defaultConnectivityForKind('Aisle', 1, 1, 3, 4)).toBe(GRID_DIR.East | GRID_DIR.South)
    expect(defaultConnectivityForKind('ChargingStation', 1, 3, 3, 4)).toBe(
      GRID_DIR.East | GRID_DIR.South | GRID_DIR.West,
    )
  })

  it('formatLocationCode 与后端 LocationCode.Format 完全一致', () => {
    expect(formatLocationCode(2, 5, 3)).toBe('R2-C05-L03')
    expect(formatLocationCode(10, 12, 1)).toBe('R10-C12-L01')
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/http.spec.ts` 写入：

```ts
import { describe, it, expect, vi } from 'vitest'
import type { AxiosAdapter, InternalAxiosRequestConfig } from 'axios'
import { createHttpClient } from '@/api/http'
import { ApiError } from '@/types/api'

describe('http 客户端拦截器', () => {
  it('自动注入 Authorization Bearer 令牌并解包 ApiResponse', async () => {
    let capturedAuth: string | undefined
    const adapter: AxiosAdapter = async (config: InternalAxiosRequestConfig) => {
      capturedAuth = String(config.headers.Authorization ?? '')
      return {
        data: { success: true, data: { value: 42 }, message: null },
        status: 200,
        statusText: 'OK',
        headers: {},
        config,
      }
    }

    const client = createHttpClient({
      adapter,
      getToken: () => 'jwt-token-123',
      onUnauthorized: vi.fn(),
      onForbidden: vi.fn(),
    })

    const res = await client.get<{ success: boolean; data: { value: number } }>('/v1/test')
    expect(capturedAuth).toBe('Bearer jwt-token-123')
    expect(res.data.data.value).toBe(42)
  })

  it('401 触发 onUnauthorized 并抛出带 ProblemDetails 详情的 ApiError', async () => {
    const onUnauthorized = vi.fn()
    const adapter: AxiosAdapter = async (config: InternalAxiosRequestConfig) => {
      throw {
        isAxiosError: true,
        config,
        response: {
          status: 401,
          data: { status: 401, title: '未授权访问', detail: '账号已停用' },
        },
      }
    }

    const client = createHttpClient({
      adapter,
      getToken: () => 'expired',
      onUnauthorized,
      onForbidden: vi.fn(),
    })

    await expect(client.get('/v1/auth/me')).rejects.toMatchObject<Partial<ApiError>>({
      status: 401,
      message: '账号已停用',
    })
    expect(onUnauthorized).toHaveBeenCalledTimes(1)
  })

  it('403 触发 onForbidden 且不触发登出', async () => {
    const onUnauthorized = vi.fn()
    const onForbidden = vi.fn()
    const adapter: AxiosAdapter = async (config: InternalAxiosRequestConfig) => {
      throw {
        isAxiosError: true,
        config,
        response: {
          status: 403,
          data: { status: 403, title: '无权限', detail: '仅管理员可发布布局' },
        },
      }
    }

    const client = createHttpClient({
      adapter,
      getToken: () => 'operator-jwt',
      onUnauthorized,
      onForbidden,
    })

    await expect(client.post('/v1/layouts/publish', {})).rejects.toMatchObject<Partial<ApiError>>({
      status: 403,
      message: '仅管理员可发布布局',
    })
    expect(onForbidden).toHaveBeenCalledWith('仅管理员可发布布局')
    expect(onUnauthorized).not.toHaveBeenCalled()
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/api/__tests__/layouts.spec.ts` 写入：

```ts
import { describe, it, expect } from 'vitest'
import { toLayoutDraftDto, fromPublishedLayoutDto } from '@/api/layouts'
import { GRID_DIR } from '@/utils/connectivityCodec'
import type { LayoutDraftModel, PublishedLayoutDto } from '@/types/layout'

describe('layouts DTO 与内部模型互转', () => {
  it('将内部位掩码转为逗号分隔枚举字符串供后端反序列化', () => {
    const draft: LayoutDraftModel = {
      warehouseName: '主仓库',
      rows: 1,
      columns: 2,
      layers: 1,
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'ChargingStation', connectivity: GRID_DIR.East },
        { layer: 1, row: 1, column: 2, kind: 'Location', connectivity: GRID_DIR.West },
      ],
      devices: [
        { deviceId: 'SHUTTLE-01', kind: 'Shuttle', port: 5101, row: 1, column: 1, layer: 1, initialBattery: 90 },
      ],
      chargingStations: [{ code: 'CHG-L1', layer: 1, row: 1, column: 1 }],
      buffers: [],
    }

    const dto = toLayoutDraftDto(draft)
    expect(dto.cells[0].connectivity).toBe('East')
    expect(dto.cells[1].connectivity).toBe('West')
  })

  it('将后端返回的 PublishedLayoutDto 解析为位掩码模型', () => {
    const dto: PublishedLayoutDto = {
      warehouseId: 1,
      warehouseName: '主仓库',
      rows: 1,
      columns: 2,
      layers: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:00:00Z',
      cells: [
        { layer: 1, row: 1, column: 1, kind: 'Aisle', connectivity: 'East, South' },
        { layer: 1, row: 1, column: 2, kind: 'Location', connectivity: 'None' },
      ],
      devices: [],
      chargingStations: [],
      buffers: [],
    }

    const model = fromPublishedLayoutDto(dto)
    expect(model.currentVersionNumber).toBe(3)
    expect(model.cells[0].connectivity).toBe(GRID_DIR.East | GRID_DIR.South)
    expect(model.cells[1].connectivity).toBe(GRID_DIR.None)
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run -- src/utils/__tests__/connectivityCodec.spec.ts src/api/__tests__/http.spec.ts src/api/__tests__/layouts.spec.ts
```
Expected: FAIL（模块不存在）。

- [ ] **Step 3: 实现全部类型定义与 `connectivityCodec.ts`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/types/api.ts` 写入：

```ts
export interface ApiResponse<T> {
  success: boolean
  data: T | null
  message: string | null
}

export interface ProblemDetails {
  status?: number
  title?: string
  detail?: string
  instance?: string
  traceId?: string
  errors?: Record<string, string[]>
}

export class ApiError extends Error {
  readonly status: number
  readonly title: string
  readonly detail: string
  readonly traceId?: string

  constructor(status: number, message: string, title = '请求失败', traceId?: string) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.title = title
    this.detail = message
    this.traceId = traceId
  }
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/types/auth.ts` 写入：

```ts
export type UserRole = 'Admin' | 'Operator' | 'Viewer'

export interface LoginRequest {
  userName: string
  password: string
}

export interface LoginResponse {
  token: string
  expiresAt: string
  userName: string
  displayName: string
  roles: UserRole[]
}

export interface CurrentUser {
  id: string
  userName: string
  displayName: string
  isActive: boolean
  roles: UserRole[]
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/types/layout.ts` 写入：

```ts
export type GridCellKind = 'Location' | 'Aisle' | 'ChargingStation' | 'Buffer' | 'HoistAccess'

export type DeviceKind = 'Shuttle' | 'Conveyor' | 'Lift'

export interface LayoutCellDto {
  layer: number
  row: number
  column: number
  kind: GridCellKind
  connectivity: string
}

export interface LayoutCellModel {
  layer: number
  row: number
  column: number
  kind: GridCellKind
  connectivity: number
}

export interface LayoutDeviceDto {
  deviceId: string
  kind: DeviceKind
  port: number
  row: number
  column: number
  layer: number
  initialBattery: number | null
}

export type LayoutDeviceModel = LayoutDeviceDto

export interface LayoutChargingStationDto {
  code: string
  layer: number
  row: number
  column: number
}

export type LayoutChargingStationModel = LayoutChargingStationDto

export interface LayoutBufferDto {
  code: string
  layer: number
  row: number
  column: number
  capacity: number
}

export type LayoutBufferModel = LayoutBufferDto

export interface LayoutDraftDto {
  warehouseName: string
  rows: number
  columns: number
  layers: number
  cells: LayoutCellDto[]
  devices: LayoutDeviceDto[]
  chargingStations: LayoutChargingStationDto[]
  buffers: LayoutBufferDto[]
}

export interface LayoutDraftModel {
  warehouseName: string
  rows: number
  columns: number
  layers: number
  cells: LayoutCellModel[]
  devices: LayoutDeviceModel[]
  chargingStations: LayoutChargingStationModel[]
  buffers: LayoutBufferModel[]
}

export interface LayoutVersionSummary {
  id: number
  versionNumber: number
  publishedAt: string
}

export interface PublishedLayoutDto {
  warehouseId: number
  warehouseName: string
  rows: number
  columns: number
  layers: number
  currentVersionNumber: number
  publishedAt: string
  cells: LayoutCellDto[]
  devices: LayoutDeviceDto[]
  chargingStations: LayoutChargingStationDto[]
  buffers: LayoutBufferDto[]
}

export interface PublishedLayoutModel extends LayoutDraftModel {
  warehouseId: number
  currentVersionNumber: number
  publishedAt: string
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/types/realtime.ts` 写入：

```ts
import type { DeviceKind } from './layout'

export type DeviceRunState = 'Idle' | 'Busy' | 'Fault' | 'Charging' | 'Offline'

export type DeviceChargingState = 'NotCharging' | 'Charging' | 'FullyCharged'

export type TransferTaskType =
  | 'Inbound'
  | 'Outbound'
  | 'Move'
  | 'Clearance'
  | 'Restore'
  | 'Charge'
  | 'LeaveCharger'

export type TransferTaskStatus = 'Queued' | 'Executing' | 'Completed' | 'Failed'

export type TaskStepStatus = 'Pending' | 'Dispatching' | 'Accepted' | 'Running' | 'Completed' | 'Failed' | 'TimedOut'

export interface DeviceStatusChangedEvent {
  deviceId: string
  kind: DeviceKind
  state: DeviceRunState
  batteryLevel: number | null
  chargingState: DeviceChargingState
  row: number | null
  column: number | null
  layer: number | null
  isLoaded: boolean
  inHoist: boolean
  hoistId: string | null
  updatedAt: string
}

export interface TaskProgressEvent {
  taskId: number
  taskNo: string
  taskType: TransferTaskType
  taskStatus: TransferTaskStatus
  stepId: number
  deviceId: string
  command: string
  stepStatus: TaskStepStatus
  segmentIndex: number
  occurredAt: string
}

export interface TaskTerminalEvent {
  taskId: number
  taskNo: string
  taskType: TransferTaskType
  status: TransferTaskStatus
  errorCode: string | null
  occurredAt: string
}

export interface LayoutPublishedEvent {
  warehouseId: number
  versionNumber: number
  publishedAt: string
}

export interface TaskWaitingEvent {
  taskId: number
  taskNo: string
  deviceId: string
  resourceKey: string
  waitedSeconds: number
  occurredAt: string
}

export interface TaskReroutedEvent {
  taskId: number
  taskNo: string
  deviceId: string
  rerouteCount: number
  succeeded: boolean
  detail: string
  occurredAt: string
}

export interface RelocationCreatedEvent {
  parentTaskId: number
  childTaskId: number
  childTaskNo: string
  taskType: TransferTaskType
  sourceCode: string
  targetCode: string
  occurredAt: string
}

export interface MonitorEventMap {
  DeviceStatusChanged: DeviceStatusChangedEvent
  TaskProgress: TaskProgressEvent
  TaskCompleted: TaskTerminalEvent
  TaskFailed: TaskTerminalEvent
  LayoutPublished: LayoutPublishedEvent
  TaskWaiting: TaskWaitingEvent
  TaskRerouted: TaskReroutedEvent
  RelocationCreated: RelocationCreatedEvent
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/connectivityCodec.ts` 写入：

```ts
import type { GridCellKind } from '@/types/layout'

export const GRID_DIR = {
  None: 0,
  North: 1,
  East: 2,
  South: 4,
  West: 8,
} as const

export type GridDirectionFlag = (typeof GRID_DIR)[keyof typeof GRID_DIR]

export const ALL_GRID_DIRS = GRID_DIR.North | GRID_DIR.East | GRID_DIR.South | GRID_DIR.West

export const DIRECTION_LIST: ReadonlyArray<{
  flag: number
  name: 'North' | 'East' | 'South' | 'West'
  label: string
  opposite: number
  dRow: number
  dCol: number
}> = [
  { flag: GRID_DIR.North, name: 'North', label: '北（上）', opposite: GRID_DIR.South, dRow: -1, dCol: 0 },
  { flag: GRID_DIR.East, name: 'East', label: '东（右）', opposite: GRID_DIR.West, dRow: 0, dCol: 1 },
  { flag: GRID_DIR.South, name: 'South', label: '南（下）', opposite: GRID_DIR.North, dRow: 1, dCol: 0 },
  { flag: GRID_DIR.West, name: 'West', label: '西（左）', opposite: GRID_DIR.East, dRow: 0, dCol: -1 },
]

const NAME_TO_FLAG: Record<string, number> = {
  none: GRID_DIR.None,
  north: GRID_DIR.North,
  east: GRID_DIR.East,
  south: GRID_DIR.South,
  west: GRID_DIR.West,
}

export function formatGridDirection(mask: number): string {
  const clean = mask & ALL_GRID_DIRS
  if (clean === 0) return 'None'
  return DIRECTION_LIST.filter((d) => (clean & d.flag) !== 0)
    .map((d) => d.name)
    .join(', ')
}

export function parseGridDirection(raw: string | string[] | number | null | undefined): number {
  if (typeof raw === 'number' && Number.isFinite(raw)) {
    return raw & ALL_GRID_DIRS
  }
  const tokens = Array.isArray(raw)
    ? raw
    : typeof raw === 'string'
      ? raw.split(',')
      : []

  let mask = 0
  for (const token of tokens) {
    const flag = NAME_TO_FLAG[token.trim().toLowerCase()]
    if (flag !== undefined) {
      mask |= flag
    }
  }
  return mask & ALL_GRID_DIRS
}

export function oppositeDirection(flag: number): number {
  const found = DIRECTION_LIST.find((d) => d.flag === flag)
  return found ? found.opposite : GRID_DIR.None
}

export function directionDelta(flag: number): { dRow: number; dCol: number } {
  const found = DIRECTION_LIST.find((d) => d.flag === flag)
  return found ? { dRow: found.dRow, dCol: found.dCol } : { dRow: 0, dCol: 0 }
}

export function clampConnectivityToBounds(
  mask: number,
  row: number,
  col: number,
  rows: number,
  cols: number,
): number {
  let result = mask & ALL_GRID_DIRS
  if (row <= 1) result &= ~GRID_DIR.North
  if (row >= rows) result &= ~GRID_DIR.South
  if (col <= 1) result &= ~GRID_DIR.West
  if (col >= cols) result &= ~GRID_DIR.East
  return result
}

export function defaultConnectivityForKind(
  kind: GridCellKind,
  row: number,
  col: number,
  rows: number,
  cols: number,
): number {
  const base = kind === 'Location' ? GRID_DIR.East | GRID_DIR.West : ALL_GRID_DIRS
  return clampConnectivityToBounds(base, row, col, rows, cols)
}

export function formatLocationCode(row: number, column: number, layer: number): string {
  const c = String(column).padStart(2, '0')
  const l = String(layer).padStart(2, '0')
  return `R${row}-C${c}-L${l}`
}
```

- [ ] **Step 4: 实现 HTTP 客户端与 Auth / Layouts API 模块**

在 `WcsDemoSolution/src/WcsDemo.Web/src/api/http.ts` 写入：

```ts
import axios, {
  type AxiosAdapter,
  type AxiosError,
  type AxiosInstance,
  type AxiosResponse,
} from 'axios'
import { ApiError, type ApiResponse, type ProblemDetails } from '@/types/api'

export interface HttpAuthHooks {
  getToken: () => string | null
  onUnauthorized: () => void
  onForbidden: (message: string) => void
}

export interface CreateHttpOptions extends HttpAuthHooks {
  baseURL?: string
  adapter?: AxiosAdapter
}

const defaultHooks: HttpAuthHooks = {
  getToken: () => null,
  onUnauthorized: () => {},
  onForbidden: () => {},
}

let activeHooks: HttpAuthHooks = { ...defaultHooks }

export function configureHttpAuth(hooks: Partial<HttpAuthHooks>): void {
  activeHooks = { ...activeHooks, ...hooks }
}

function extractProblemMessage(data: unknown, fallback: string): { title: string; detail: string; traceId?: string } {
  if (data && typeof data === 'object') {
    const pd = data as ProblemDetails
    if (pd.detail && pd.detail.trim().length > 0) {
      return { title: pd.title || fallback, detail: pd.detail, traceId: pd.traceId }
    }
    if (pd.errors) {
      const firstKey = Object.keys(pd.errors)[0]
      const firstMsg = firstKey ? pd.errors[firstKey]?.[0] : undefined
      if (firstMsg) {
        return { title: pd.title || fallback, detail: firstMsg, traceId: pd.traceId }
      }
    }
    if (pd.title) {
      return { title: pd.title, detail: pd.title, traceId: pd.traceId }
    }
  }
  return { title: fallback, detail: fallback }
}

export function createHttpClient(options?: Partial<CreateHttpOptions>): AxiosInstance {
  const instance = axios.create({
    baseURL: options?.baseURL ?? '/api',
    timeout: 15000,
    headers: { 'Content-Type': 'application/json' },
    adapter: options?.adapter,
  })

  const getHooks = (): HttpAuthHooks => ({
    getToken: options?.getToken ?? activeHooks.getToken,
    onUnauthorized: options?.onUnauthorized ?? activeHooks.onUnauthorized,
    onForbidden: options?.onForbidden ?? activeHooks.onForbidden,
  })

  instance.interceptors.request.use((config) => {
    const token = getHooks().getToken()
    if (token) {
      config.headers = config.headers ?? {}
      config.headers.Authorization = `Bearer ${token}`
    }
    return config
  })

  instance.interceptors.response.use(
    (response) => response,
    (error: AxiosError<ProblemDetails>) => {
      const status = error.response?.status ?? 0
      const hooks = getHooks()
      const defaultMsg =
        status === 0
          ? '无法连接服务器，请检查后端服务是否启动'
          : status === 401
            ? '登录状态已失效，请重新登录'
            : status === 403
              ? '当前账号无权执行该操作'
              : `请求失败（HTTP ${status}）`

      const parsed = extractProblemMessage(error.response?.data, defaultMsg)

      if (status === 401) {
        const requestUrl = error.config?.url ?? ''
        if (!requestUrl.includes('/auth/login')) {
          hooks.onUnauthorized()
        }
      } else if (status === 403) {
        hooks.onForbidden(parsed.detail)
      }

      return Promise.reject(new ApiError(status, parsed.detail, parsed.title, parsed.traceId))
    },
  )

  return instance
}

export const httpClient = createHttpClient()

export async function unwrapData<T>(request: Promise<AxiosResponse<ApiResponse<T>>>): Promise<T> {
  const response = await request
  const body = response.data
  if (!body || !body.success || body.data === null || body.data === undefined) {
    throw new ApiError(response.status, body?.message || '接口未返回有效数据')
  }
  return body.data
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/api/auth.ts` 写入：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type { CurrentUser, LoginRequest, LoginResponse } from '@/types/auth'

export function loginApi(payload: LoginRequest): Promise<LoginResponse> {
  return unwrapData(httpClient.post<ApiResponse<LoginResponse>>('/v1/auth/login', payload))
}

export function getCurrentUserApi(): Promise<CurrentUser> {
  return unwrapData(httpClient.get<ApiResponse<CurrentUser>>('/v1/auth/me'))
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/api/layouts.ts` 写入：

```ts
import { httpClient, unwrapData } from './http'
import type { ApiResponse } from '@/types/api'
import type {
  LayoutDraftDto,
  LayoutDraftModel,
  LayoutVersionSummary,
  PublishedLayoutDto,
  PublishedLayoutModel,
} from '@/types/layout'
import { formatGridDirection, parseGridDirection } from '@/utils/connectivityCodec'

export function toLayoutDraftDto(draft: LayoutDraftModel): LayoutDraftDto {
  return {
    warehouseName: draft.warehouseName,
    rows: draft.rows,
    columns: draft.columns,
    layers: draft.layers,
    cells: draft.cells.map((c) => ({
      layer: c.layer,
      row: c.row,
      column: c.column,
      kind: c.kind,
      connectivity: formatGridDirection(c.connectivity),
    })),
    devices: draft.devices.map((d) => ({ ...d })),
    chargingStations: draft.chargingStations.map((s) => ({ ...s })),
    buffers: draft.buffers.map((b) => ({ ...b })),
  }
}

export function fromPublishedLayoutDto(dto: PublishedLayoutDto): PublishedLayoutModel {
  return {
    warehouseId: dto.warehouseId,
    warehouseName: dto.warehouseName,
    rows: dto.rows,
    columns: dto.columns,
    layers: dto.layers,
    currentVersionNumber: dto.currentVersionNumber,
    publishedAt: dto.publishedAt,
    cells: dto.cells.map((c) => ({
      layer: c.layer,
      row: c.row,
      column: c.column,
      kind: c.kind,
      connectivity: parseGridDirection(c.connectivity),
    })),
    devices: dto.devices.map((d) => ({ ...d })),
    chargingStations: dto.chargingStations.map((s) => ({ ...s })),
    buffers: dto.buffers.map((b) => ({ ...b })),
  }
}

export async function getCurrentLayoutApi(): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(httpClient.get<ApiResponse<PublishedLayoutDto>>('/v1/layouts/current'))
  return fromPublishedLayoutDto(dto)
}

export function listLayoutVersionsApi(): Promise<LayoutVersionSummary[]> {
  return unwrapData(httpClient.get<ApiResponse<LayoutVersionSummary[]>>('/v1/layouts/versions'))
}

export async function getLayoutVersionApi(version: number): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.get<ApiResponse<PublishedLayoutDto>>(`/v1/layouts/versions/${version}`),
  )
  return fromPublishedLayoutDto(dto)
}

export async function publishLayoutApi(draft: LayoutDraftModel): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.post<ApiResponse<PublishedLayoutDto>>('/v1/layouts/publish', toLayoutDraftDto(draft)),
  )
  return fromPublishedLayoutDto(dto)
}

export async function rollbackLayoutApi(version: number): Promise<PublishedLayoutModel> {
  const dto = await unwrapData(
    httpClient.post<ApiResponse<PublishedLayoutDto>>(`/v1/layouts/rollback/${version}`),
  )
  return fromPublishedLayoutDto(dto)
}
```

- [ ] **Step 5: 运行测试与类型检查确认全部通过**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run; if ($LASTEXITCODE -eq 0) { npm run typecheck }; if ($LASTEXITCODE -eq 0) { npm run lint }
```
Expected: 全部测试通过、0 类型错误、0 lint 错误。

- [ ] **Step 6: 提交 Task 2**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src
git commit -m "feat(web): 添加前后端类型契约、联通编解码与 HTTP/布局 API 客户端"
```

---
### Task 3: 认证状态存储、RBAC 路由守卫与 SignalR 实时连接基础

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/stores/auth.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/composables/useAuth.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/composables/useRealtime.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/router/guards.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/auth.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/router/__tests__/guards.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/composables/__tests__/useRealtime.spec.ts`

**Interfaces:**
- Consumes: Task 2（`loginApi`、`getCurrentUserApi`、`UserRole`、`CurrentUser`、`MonitorEventMap`）
- Produces:
  - `useAuthStore()`：`token`、`expiresAt`、`user`、`isAuthenticated`、`isAdmin`、`isOperatorOrAbove`、`hasAnyRole(roles)`、`login(req)`、`restoreSession()`、`logout()`
  - `useAuth()`：面向组件的权限判断与登出方法
  - `useRealtime()`：`status`（`'disconnected' | 'connecting' | 'connected' | 'reconnecting'`）、`connect()`、`disconnect()`、`on<K>(event, handler)`（返回取消订阅函数）
  - `installAuthGuard(router)`、`APP_NAV_GROUPS`、`AppRouteMeta`

- [ ] **Step 1: 编写失败的单元测试（Auth Store、RBAC 路由守卫、SignalR `useRealtime`）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/auth.spec.ts` 写入：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { setActivePinia, createPinia } from 'pinia'
import { useAuthStore, AUTH_STORAGE_KEY } from '@/stores/auth'
import * as authApi from '@/api/auth'

vi.mock('@/api/auth', () => ({
  loginApi: vi.fn(),
  getCurrentUserApi: vi.fn(),
}))

describe('useAuthStore 认证状态管理', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('登录成功后持久化令牌与用户信息并正确计算角色权限', async () => {
    vi.mocked(authApi.loginApi).mockResolvedValue({
      token: 'jwt-abc',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      userName: 'admin',
      displayName: '系统管理员',
      roles: ['Admin'],
    })

    const store = useAuthStore()
    await store.login({ userName: 'admin', password: 'Admin@123' })

    expect(store.isAuthenticated).toBe(true)
    expect(store.isAdmin).toBe(true)
    expect(store.isOperatorOrAbove).toBe(true)
    expect(store.user?.displayName).toBe('系统管理员')
    expect(localStorage.getItem(AUTH_STORAGE_KEY)).toContain('jwt-abc')
  })

  it('令牌过期时视为未认证并在登出后清理缓存', () => {
    localStorage.setItem(
      AUTH_STORAGE_KEY,
      JSON.stringify({
        token: 'old-jwt',
        expiresAt: new Date(Date.now() - 10_000).toISOString(),
        user: { id: '1', userName: 'viewer', displayName: '观察员', isActive: true, roles: ['Viewer'] },
      }),
    )

    const store = useAuthStore()
    expect(store.isAuthenticated).toBe(false)

    store.logout()
    expect(store.token).toBeNull()
    expect(localStorage.getItem(AUTH_STORAGE_KEY)).toBeNull()
  })

  it('restoreSession 调用 /auth/me 刷新最新角色并在失败时登出', async () => {
    localStorage.setItem(
      AUTH_STORAGE_KEY,
      JSON.stringify({
        token: 'valid-jwt',
        expiresAt: new Date(Date.now() + 3600_000).toISOString(),
        user: null,
      }),
    )
    vi.mocked(authApi.getCurrentUserApi).mockResolvedValue({
      id: 'u-1',
      userName: 'op1',
      displayName: '操作员',
      isActive: true,
      roles: ['Operator'],
    })

    const store = useAuthStore()
    const ok = await store.restoreSession()
    expect(ok).toBe(true)
    expect(store.isOperatorOrAbove).toBe(true)
    expect(store.isAdmin).toBe(false)

    vi.mocked(authApi.getCurrentUserApi).mockRejectedValue(new Error('401'))
    const ok2 = await store.restoreSession()
    expect(ok2).toBe(false)
    expect(store.token).toBeNull()
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/router/__tests__/guards.spec.ts` 写入：

```ts
import { describe, it, expect, beforeEach } from 'vitest'
import { createRouter, createMemoryHistory } from 'vue-router'
import { setActivePinia, createPinia } from 'pinia'
import { installAuthGuard } from '@/router/guards'
import { useAuthStore } from '@/stores/auth'

const Dummy = { template: '<div />' }

function makeRouter() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'Login', component: Dummy, meta: { requiresAuth: false } },
      { path: '/403', name: 'Forbidden', component: Dummy, meta: { requiresAuth: true } },
      {
        path: '/warehouse/modeler',
        name: 'LayoutModeler',
        component: Dummy,
        meta: { requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: '/system/users',
        name: 'Users',
        component: Dummy,
        meta: { requiresAuth: true, roles: ['Admin'] },
      },
    ],
  })
  installAuthGuard(router)
  return router
}

describe('RBAC 路由守卫', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
  })

  it('未登录访问受保护页面时重定向至登录页并携带 redirect', async () => {
    const router = makeRouter()
    await router.push('/warehouse/modeler')
    expect(router.currentRoute.value.name).toBe('Login')
    expect(router.currentRoute.value.query.redirect).toBe('/warehouse/modeler')
  })

  it('已登录但缺少角色权限时重定向至 403', async () => {
    const store = useAuthStore()
    store.setSession({
      token: 'jwt-viewer',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'v1', displayName: '访客', isActive: true, roles: ['Viewer'] },
    })

    const router = makeRouter()
    await router.push('/system/users')
    expect(router.currentRoute.value.name).toBe('Forbidden')

    await router.push('/warehouse/modeler')
    expect(router.currentRoute.value.name).toBe('LayoutModeler')
  })

  it('已登录访问 /login 时自动跳转默认主页', async () => {
    const store = useAuthStore()
    store.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const router = makeRouter()
    await router.push('/login')
    expect(router.currentRoute.value.path).toBe('/warehouse/modeler')
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/composables/__tests__/useRealtime.spec.ts` 写入：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { createRealtimeClient, type HubConnectionLike } from '@/composables/useRealtime'

function createFakeConnection(): HubConnectionLike & {
  emit: (event: string, payload: unknown) => void
  startMock: ReturnType<typeof vi.fn>
  stopMock: ReturnType<typeof vi.fn>
} {
  const listeners = new Map<string, Set<(...args: unknown[]) => void>>()
  const startMock = vi.fn().mockResolvedValue(undefined)
  const stopMock = vi.fn().mockResolvedValue(undefined)

  return {
    startMock,
    stopMock,
    start: startMock,
    stop: stopMock,
    on(event: string, handler: (...args: unknown[]) => void) {
      if (!listeners.has(event)) listeners.set(event, new Set())
      listeners.get(event)!.add(handler)
    },
    off(event: string, handler: (...args: unknown[]) => void) {
      listeners.get(event)?.delete(handler)
    },
    onreconnecting: vi.fn(),
    onreconnected: vi.fn(),
    onclose: vi.fn(),
    emit(event: string, payload: unknown) {
      listeners.get(event)?.forEach((fn) => fn(payload))
    },
  }
}

describe('useRealtime SignalR 封装', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })

  it('支持类型化事件订阅、分发与取消订阅', async () => {
    const fake = createFakeConnection()
    const client = createRealtimeClient(() => fake)

    const received: number[] = []
    const unsubscribe = client.on('LayoutPublished', (ev) => {
      received.push(ev.versionNumber)
    })

    await client.connect()
    expect(client.status.value).toBe('connected')

    fake.emit('LayoutPublished', { warehouseId: 1, versionNumber: 5, publishedAt: '2026-11-30T10:00:00Z' })
    expect(received).toEqual([5])

    unsubscribe()
    fake.emit('LayoutPublished', { warehouseId: 1, versionNumber: 6, publishedAt: '2026-11-30T10:05:00Z' })
    expect(received).toEqual([5])

    await client.disconnect()
    expect(client.status.value).toBe('disconnected')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run -- src/stores/__tests__/auth.spec.ts src/router/__tests__/guards.spec.ts src/composables/__tests__/useRealtime.spec.ts
```
Expected: FAIL（模块不存在）。

- [ ] **Step 3: 实现 `src/stores/auth.ts`、`src/composables/useAuth.ts`、`src/composables/useRealtime.ts` 与 `src/router/guards.ts`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/stores/auth.ts` 写入：

```ts
import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import { getCurrentUserApi, loginApi } from '@/api/auth'
import type { CurrentUser, LoginRequest, UserRole } from '@/types/auth'

export const AUTH_STORAGE_KEY = 'wcs_demo_auth_session_v1'

interface StoredSession {
  token: string
  expiresAt: string
  user: CurrentUser | null
}

function readStoredSession(): StoredSession | null {
  try {
    const raw = localStorage.getItem(AUTH_STORAGE_KEY)
    if (!raw) return null
    const parsed = JSON.parse(raw) as Partial<StoredSession>
    if (typeof parsed.token !== 'string' || typeof parsed.expiresAt !== 'string') return null
    return {
      token: parsed.token,
      expiresAt: parsed.expiresAt,
      user: parsed.user ?? null,
    }
  } catch {
    return null
  }
}

export const useAuthStore = defineStore('auth', () => {
  const initial = readStoredSession()
  const token = ref<string | null>(initial?.token ?? null)
  const expiresAt = ref<string | null>(initial?.expiresAt ?? null)
  const user = ref<CurrentUser | null>(initial?.user ?? null)
  const sessionVerified = ref(false)

  const isExpired = computed(() => {
    if (!expiresAt.value) return true
    const ts = Date.parse(expiresAt.value)
    return Number.isNaN(ts) || ts <= Date.now()
  })

  const isAuthenticated = computed(() => Boolean(token.value) && !isExpired.value)

  const roles = computed<UserRole[]>(() => user.value?.roles ?? [])

  const isAdmin = computed(() => roles.value.includes('Admin'))

  const isOperatorOrAbove = computed(
    () => roles.value.includes('Admin') || roles.value.includes('Operator'),
  )

  function hasAnyRole(allowed?: readonly UserRole[]): boolean {
    if (!allowed || allowed.length === 0) return true
    return allowed.some((r) => roles.value.includes(r))
  }

  function persist(): void {
    if (!token.value || !expiresAt.value) {
      localStorage.removeItem(AUTH_STORAGE_KEY)
      return
    }
    const payload: StoredSession = {
      token: token.value,
      expiresAt: expiresAt.value,
      user: user.value,
    }
    localStorage.setItem(AUTH_STORAGE_KEY, JSON.stringify(payload))
  }

  function setSession(session: StoredSession): void {
    token.value = session.token
    expiresAt.value = session.expiresAt
    user.value = session.user
    sessionVerified.value = true
    persist()
  }

  async function login(payload: LoginRequest): Promise<void> {
    const res = await loginApi(payload)
    setSession({
      token: res.token,
      expiresAt: res.expiresAt,
      user: {
        id: res.userName,
        userName: res.userName,
        displayName: res.displayName,
        isActive: true,
        roles: res.roles,
      },
    })
  }

  async function restoreSession(): Promise<boolean> {
    if (!isAuthenticated.value) {
      logout()
      return false
    }
    try {
      const me = await getCurrentUserApi()
      user.value = me
      sessionVerified.value = true
      persist()
      return true
    } catch {
      logout()
      return false
    }
  }

  function logout(): void {
    token.value = null
    expiresAt.value = null
    user.value = null
    sessionVerified.value = false
    localStorage.removeItem(AUTH_STORAGE_KEY)
  }

  return {
    token,
    expiresAt,
    user,
    roles,
    sessionVerified,
    isAuthenticated,
    isAdmin,
    isOperatorOrAbove,
    hasAnyRole,
    setSession,
    login,
    restoreSession,
    logout,
  }
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/composables/useAuth.ts` 写入：

```ts
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import type { UserRole } from '@/types/auth'

export function useAuth() {
  const authStore = useAuthStore()
  const router = useRouter()

  const userName = computed(() => authStore.user?.userName ?? '')
  const displayName = computed(() => authStore.user?.displayName || authStore.user?.userName || '')
  const primaryRole = computed<UserRole | ''>(() => authStore.roles[0] ?? '')

  async function logoutAndRedirect(): Promise<void> {
    authStore.logout()
    await router.push({ name: 'Login' })
  }

  return {
    authStore,
    userName,
    displayName,
    primaryRole,
    isAuthenticated: computed(() => authStore.isAuthenticated),
    isAdmin: computed(() => authStore.isAdmin),
    isOperatorOrAbove: computed(() => authStore.isOperatorOrAbove),
    hasAnyRole: (roles?: readonly UserRole[]) => authStore.hasAnyRole(roles),
    logoutAndRedirect,
  }
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/composables/useRealtime.ts` 写入：

```ts
import { ref, type Ref } from 'vue'
import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr'
import { useAuthStore } from '@/stores/auth'
import type { MonitorEventMap } from '@/types/realtime'

export type RealtimeStatus = 'disconnected' | 'connecting' | 'connected' | 'reconnecting'

export interface HubConnectionLike {
  start(): Promise<void>
  stop(): Promise<void>
  on(eventName: string, handler: (...args: unknown[]) => void): void
  off(eventName: string, handler: (...args: unknown[]) => void): void
  onreconnecting(callback: (error?: Error) => void): void
  onreconnected(callback: (connectionId?: string) => void): void
  onclose(callback: (error?: Error) => void): void
}

export interface RealtimeClient {
  status: Ref<RealtimeStatus>
  connect(): Promise<void>
  disconnect(): Promise<void>
  on<K extends keyof MonitorEventMap>(
    event: K,
    handler: (payload: MonitorEventMap[K]) => void,
  ): () => void
}

export function createRealtimeClient(connectionFactory: () => HubConnectionLike): RealtimeClient {
  const status = ref<RealtimeStatus>('disconnected')
  let connection: HubConnectionLike | null = null
  const handlers = new Map<string, Set<(payload: unknown) => void>>()

  function ensureConnection(): HubConnectionLike {
    if (connection) return connection
    const conn = connectionFactory()
    conn.onreconnecting(() => {
      status.value = 'reconnecting'
    })
    conn.onreconnected(() => {
      status.value = 'connected'
    })
    conn.onclose(() => {
      status.value = 'disconnected'
    })

    for (const [event, set] of handlers.entries()) {
      for (const fn of set) {
        conn.on(event, fn)
      }
    }
    connection = conn
    return conn
  }

  async function connect(): Promise<void> {
    if (status.value === 'connected' || status.value === 'connecting') return
    status.value = 'connecting'
    try {
      const conn = ensureConnection()
      await conn.start()
      status.value = 'connected'
    } catch (err) {
      status.value = 'disconnected'
      throw err
    }
  }

  async function disconnect(): Promise<void> {
    if (!connection) {
      status.value = 'disconnected'
      return
    }
    const target = connection
    connection = null
    try {
      await target.stop()
    } finally {
      status.value = 'disconnected'
    }
  }

  function on<K extends keyof MonitorEventMap>(
    event: K,
    handler: (payload: MonitorEventMap[K]) => void,
  ): () => void {
    const key = String(event)
    const wrapped = handler as unknown as (payload: unknown) => void
    if (!handlers.has(key)) {
      handlers.set(key, new Set())
    }
    handlers.get(key)!.add(wrapped)
    connection?.on(key, wrapped)

    return () => {
      handlers.get(key)?.delete(wrapped)
      connection?.off(key, wrapped)
    }
  }

  return {
    status,
    connect,
    disconnect,
    on,
  }
}

let singletonClient: RealtimeClient | null = null

export function useRealtime(): RealtimeClient {
  if (!singletonClient) {
    singletonClient = createRealtimeClient(() => {
      const authStore = useAuthStore()
      return new HubConnectionBuilder()
        .withUrl('/hubs/monitor', {
          accessTokenFactory: () => authStore.token ?? '',
        })
        .withAutomaticReconnect([0, 2000, 5000, 10000])
        .configureLogging(LogLevel.Warning)
        .build() as unknown as HubConnectionLike
    })
  }
  return singletonClient
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/router/guards.ts` 写入：

```ts
import type { Router } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import type { UserRole } from '@/types/auth'

export interface AppRouteMeta {
  title?: string
  requiresAuth?: boolean
  roles?: UserRole[]
  group?: string
  phaseNote?: string
}

export interface NavItem {
  path: string
  title: string
  roles?: UserRole[]
  implementedInPhase6?: boolean
}

export interface NavGroup {
  key: string
  label: string
  items: NavItem[]
}

export const DEFAULT_HOME_PATH = '/warehouse/modeler'

export const APP_NAV_GROUPS: ReadonlyArray<NavGroup> = [
  {
    key: 'overview',
    label: '概览',
    items: [{ path: '/dashboard', title: '仪表盘', roles: ['Admin', 'Operator', 'Viewer'] }],
  },
  {
    key: 'warehouse',
    label: '仓库',
    items: [
      {
        path: '/warehouse/modeler',
        title: '仓库建模器',
        roles: ['Admin', 'Operator', 'Viewer'],
        implementedInPhase6: true,
      },
      { path: '/warehouse/monitor', title: '实时监控大屏', roles: ['Admin', 'Operator', 'Viewer'] },
    ],
  },
  {
    key: 'business',
    label: '业务',
    items: [
      { path: '/business/inbound', title: '入库单管理', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/business/outbound', title: '出库单管理', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/business/moves', title: '移库单管理', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/business/inventory', title: '库存查询', roles: ['Admin', 'Operator', 'Viewer'] },
    ],
  },
  {
    key: 'operations',
    label: '作业',
    items: [
      { path: '/operations/tasks', title: '任务中心', roles: ['Admin', 'Operator', 'Viewer'] },
      { path: '/operations/devices', title: '设备管理', roles: ['Admin', 'Operator', 'Viewer'] },
    ],
  },
  {
    key: 'system',
    label: '系统',
    items: [
      { path: '/system/users', title: '用户管理', roles: ['Admin'] },
      { path: '/system/roles', title: '角色权限', roles: ['Admin'] },
      { path: '/system/logs', title: '操作日志', roles: ['Admin'] },
    ],
  },
]

export function installAuthGuard(router: Router): void {
  router.beforeEach(async (to) => {
    const authStore = useAuthStore()
    const meta = (to.meta ?? {}) as AppRouteMeta
    const requiresAuth = meta.requiresAuth !== false

    if (to.name === 'Login') {
      if (authStore.isAuthenticated) {
        const redirect = typeof to.query.redirect === 'string' ? to.query.redirect : DEFAULT_HOME_PATH
        return redirect.startsWith('/') ? redirect : DEFAULT_HOME_PATH
      }
      return true
    }

    if (!requiresAuth) {
      return true
    }

    if (!authStore.isAuthenticated) {
      authStore.logout()
      return { name: 'Login', query: { redirect: to.fullPath } }
    }

    if (!authStore.sessionVerified && !authStore.user) {
      const restored = await authStore.restoreSession()
      if (!restored) {
        return { name: 'Login', query: { redirect: to.fullPath } }
      }
    }

    if (meta.roles && !authStore.hasAnyRole(meta.roles)) {
      return { name: 'Forbidden' }
    }

    return true
  })
}
```

- [ ] **Step 4: 运行测试与静态检查**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run; if ($LASTEXITCODE -eq 0) { npm run typecheck }; if ($LASTEXITCODE -eq 0) { npm run lint }
```
Expected: 全部测试通过、0 类型错误、0 lint 错误。

- [ ] **Step 5: 提交 Task 3**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src
git commit -m "feat(web): 实现认证 Store、RBAC 路由守卫与 SignalR 实时客户端封装"
```

---
### Task 4: 应用壳层、登录页、路由组装与占位视图

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/AppShell.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/LoginView.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/PlaceholderView.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/ForbiddenView.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue`（阶段 4 路由占位壳，Task 7 替换为完整建模器）
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/router/index.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/App.vue`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/main.ts`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/__tests__/smoke.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LoginView.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/__tests__/AppShell.spec.ts`

**Interfaces:**
- Consumes: Task 2（`configureHttpAuth`、`ApiError`）、Task 3（`useAuthStore`、`useAuth`、`installAuthGuard`、`APP_NAV_GROUPS`、`DEFAULT_HOME_PATH`）
- Produces:
  - `router`（包含全部 Spec 8.1 路径：`/login`、`/403`、`/dashboard`、`/warehouse/modeler`、`/warehouse/monitor`、`/business/inbound|outbound|moves|inventory`、`/operations/tasks|devices`、`/system/users|roles|logs`）
  - `AppShell.vue`（左侧分组导航 + 顶部标题/用户信息/角色标签/登出按钮 + `<router-view />`）
  - `LoginView.vue`（表单校验、登录提交、演示账号提示、错误反馈、`redirect` 回跳）

- [ ] **Step 1: 编写失败的组件测试（`LoginView.spec.ts` 与 `AppShell.spec.ts`）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LoginView.spec.ts` 写入：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import LoginView from '@/views/LoginView.vue'
import * as authApi from '@/api/auth'

vi.mock('@/api/auth', () => ({
  loginApi: vi.fn(),
  getCurrentUserApi: vi.fn(),
}))

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'Login', component: LoginView },
      { path: '/warehouse/modeler', name: 'LayoutModeler', component: { template: '<div>建模器</div>' } },
    ],
  })
}

describe('LoginView 登录页', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()
  })

  it('登录成功后跳转目标页面', async () => {
    vi.mocked(authApi.loginApi).mockResolvedValue({
      token: 'jwt-123',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      userName: 'admin',
      displayName: '系统管理员',
      roles: ['Admin'],
    })

    const router = createTestRouter()
    await router.push('/login?redirect=/warehouse/modeler')
    await router.isReady()

    const wrapper = mount(LoginView, {
      global: { plugins: [ElementPlus, router] },
    })

    await wrapper.get('input[data-testid="username-input"]').setValue('admin')
    await wrapper.get('input[data-testid="password-input"]').setValue('Admin@123')
    await wrapper.get('button[data-testid="login-submit"]').trigger('click')
    await flushPromises()

    expect(authApi.loginApi).toHaveBeenCalledWith({ userName: 'admin', password: 'Admin@123' })
    expect(router.currentRoute.value.path).toBe('/warehouse/modeler')
  })

  it('登录失败时展示后端错误消息', async () => {
    vi.mocked(authApi.loginApi).mockRejectedValue(new Error('用户名或密码错误'))

    const router = createTestRouter()
    await router.push('/login')
    await router.isReady()

    const wrapper = mount(LoginView, {
      global: { plugins: [ElementPlus, router] },
    })

    await wrapper.get('input[data-testid="username-input"]').setValue('admin')
    await wrapper.get('input[data-testid="password-input"]').setValue('wrong')
    await wrapper.get('button[data-testid="login-submit"]').trigger('click')
    await flushPromises()

    expect(wrapper.text()).toContain('用户名或密码错误')
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/__tests__/AppShell.spec.ts` 写入：

```ts
import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ElementPlus from 'element-plus'
import AppShell from '@/components/layout/AppShell.vue'
import { useAuthStore } from '@/stores/auth'

describe('AppShell 导航壳层', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
  })

  it('按角色过滤系统管理分组菜单', async () => {
    const authStore = useAuthStore()
    authStore.setSession({
      token: 'jwt-viewer',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'viewer1', displayName: '观察员', isActive: true, roles: ['Viewer'] },
    })

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        {
          path: '/',
          component: AppShell,
          children: [
            { path: 'warehouse/modeler', component: { template: '<div>建模</div>' }, meta: { title: '仓库建模器' } },
          ],
        },
      ],
    })
    await router.push('/warehouse/modeler')
    await router.isReady()

    const wrapper = mount(AppShell, {
      global: { plugins: [ElementPlus, router] },
    })

    expect(wrapper.text()).toContain('仓库建模器')
    expect(wrapper.text()).toContain('观察员')
    expect(wrapper.text()).not.toContain('用户管理')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run -- src/views/__tests__/LoginView.spec.ts src/components/layout/__tests__/AppShell.spec.ts
```
Expected: FAIL（组件不存在）。

- [ ] **Step 3: 实现 `AppShell.vue`、`LoginView.vue`、`PlaceholderView.vue`、`ForbiddenView.vue` 与初始 `LayoutModelerView.vue`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/layout/AppShell.vue` 写入：

```vue
<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Expand, Fold, SwitchButton } from '@element-plus/icons-vue'
import { APP_NAV_GROUPS } from '@/router/guards'
import { useAuth } from '@/composables/useAuth'

const route = useRoute()
const router = useRouter()
const { displayName, primaryRole, hasAnyRole, logoutAndRedirect } = useAuth()
const collapsed = ref(false)

const visibleGroups = computed(() =>
  APP_NAV_GROUPS.map((group) => ({
    ...group,
    items: group.items.filter((item) => hasAnyRole(item.roles)),
  })).filter((group) => group.items.length > 0),
)

const currentTitle = computed(() => String(route.meta?.title || 'WCS + WMS 智能立库'))

const roleTagType = computed(() => {
  if (primaryRole.value === 'Admin') return 'danger'
  if (primaryRole.value === 'Operator') return 'warning'
  return 'info'
})

function handleSelect(path: string): void {
  if (path !== route.path) {
    void router.push(path)
  }
}
</script>

<template>
  <div class="app-shell">
    <aside class="app-sidebar" :class="{ collapsed }">
      <div class="brand-bar">
        <span class="brand-dot" />
        <span v-if="!collapsed" class="brand-title">WCS + WMS 立库</span>
      </div>

      <el-scrollbar class="nav-scroll">
        <div v-for="group in visibleGroups" :key="group.key" class="nav-group">
          <div v-if="!collapsed" class="nav-group-label">{{ group.label }}</div>
          <button
            v-for="item in group.items"
            :key="item.path"
            type="button"
            class="nav-item"
            :class="{ active: route.path === item.path }"
            :title="item.title"
            @click="handleSelect(item.path)"
          >
            <span class="nav-item-text">{{ collapsed ? item.title.slice(0, 1) : item.title }}</span>
            <span v-if="!collapsed && !item.implementedInPhase6" class="nav-badge">P7</span>
          </button>
        </div>
      </el-scrollbar>
    </aside>

    <div class="app-main">
      <header class="app-header">
        <div class="header-left">
          <el-button text @click="collapsed = !collapsed">
            <el-icon :size="18">
              <Expand v-if="collapsed" />
              <Fold v-else />
            </el-icon>
          </el-button>
          <span class="page-title">{{ currentTitle }}</span>
        </div>

        <div class="header-right">
          <el-tag :type="roleTagType" size="small" effect="plain">{{ primaryRole || '访客' }}</el-tag>
          <span class="user-name">{{ displayName }}</span>
          <el-button size="small" plain :icon="SwitchButton" @click="logoutAndRedirect">
            退出登录
          </el-button>
        </div>
      </header>

      <main class="app-content">
        <router-view />
      </main>
    </div>
  </div>
</template>

<style scoped>
.app-shell {
  display: flex;
  width: 100%;
  height: 100vh;
  overflow: hidden;
}

.app-sidebar {
  width: 224px;
  background: var(--wcs-sidebar-bg);
  color: var(--wcs-sidebar-text);
  display: flex;
  flex-direction: column;
  transition: width 0.2s ease;
  flex-shrink: 0;
}

.app-sidebar.collapsed {
  width: 64px;
}

.brand-bar {
  height: 54px;
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 0 18px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.08);
  font-weight: 600;
  color: #f9fafb;
}

.brand-dot {
  width: 10px;
  height: 10px;
  border-radius: 50%;
  background: #38bdf8;
  flex-shrink: 0;
}

.nav-scroll {
  flex: 1;
  padding: 10px 8px;
}

.nav-group {
  margin-bottom: 14px;
}

.nav-group-label {
  font-size: 11px;
  color: #9ca3af;
  padding: 4px 10px;
  letter-spacing: 0.04em;
}

.nav-item {
  width: 100%;
  display: flex;
  align-items: center;
  justify-content: space-between;
  border: none;
  background: transparent;
  color: #d1d5db;
  padding: 9px 12px;
  border-radius: 6px;
  cursor: pointer;
  font-size: 13px;
  text-align: left;
  margin-bottom: 2px;
}

.nav-item:hover {
  background: rgba(255, 255, 255, 0.08);
  color: #ffffff;
}

.nav-item.active {
  background: #2563eb;
  color: #ffffff;
  font-weight: 500;
}

.nav-badge {
  font-size: 10px;
  padding: 1px 5px;
  border-radius: 4px;
  background: rgba(255, 255, 255, 0.12);
  color: #cbd5e1;
}

.app-main {
  flex: 1;
  display: flex;
  flex-direction: column;
  min-width: 0;
  background: var(--wcs-bg);
}

.app-header {
  height: 54px;
  background: var(--wcs-surface);
  border-bottom: 1px solid var(--wcs-border);
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0 18px;
  flex-shrink: 0;
}

.header-left,
.header-right {
  display: flex;
  align-items: center;
  gap: 12px;
}

.page-title {
  font-size: 16px;
  font-weight: 600;
}

.user-name {
  font-size: 13px;
  color: var(--wcs-text);
}

.app-content {
  flex: 1;
  overflow: auto;
  min-height: 0;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/views/LoginView.vue` 写入：

```vue
<script setup lang="ts">
import { reactive, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { Lock, User } from '@element-plus/icons-vue'
import { useAuthStore } from '@/stores/auth'
import { DEFAULT_HOME_PATH } from '@/router/guards'

const route = useRoute()
const router = useRouter()
const authStore = useAuthStore()

const form = reactive({
  userName: '',
  password: '',
})
const loading = ref(false)
const errorMessage = ref('')

function fillDemoAdmin(): void {
  form.userName = 'admin'
  form.password = 'Admin@123'
}

async function handleSubmit(): Promise<void> {
  errorMessage.value = ''
  if (!form.userName.trim() || !form.password) {
    errorMessage.value = '请输入用户名和密码'
    return
  }

  loading.value = true
  try {
    await authStore.login({
      userName: form.userName.trim(),
      password: form.password,
    })
    const redirect = typeof route.query.redirect === 'string' ? route.query.redirect : DEFAULT_HOME_PATH
    await router.push(redirect.startsWith('/') ? redirect : DEFAULT_HOME_PATH)
  } catch (err) {
    errorMessage.value = err instanceof Error ? err.message : '登录失败，请稍后重试'
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <div class="login-page">
    <div class="login-card">
      <div class="login-header">
        <h1>WCS + WMS 智能立库系统</h1>
        <p>四向穿梭车调度 · 2D 数字孪生建模 · 实时仓储监控</p>
      </div>

      <el-alert
        v-if="errorMessage"
        :title="errorMessage"
        type="error"
        show-icon
        :closable="false"
        class="login-alert"
      />

      <el-form label-position="top" @submit.prevent="handleSubmit">
        <el-form-item label="用户名">
          <el-input
            v-model="form.userName"
            data-testid="username-input"
            placeholder="请输入用户名"
            size="large"
            :prefix-icon="User"
            autocomplete="username"
          />
        </el-form-item>

        <el-form-item label="密码">
          <el-input
            v-model="form.password"
            data-testid="password-input"
            type="password"
            show-password
            placeholder="请输入密码"
            size="large"
            :prefix-icon="Lock"
            autocomplete="current-password"
            @keyup.enter="handleSubmit"
          />
        </el-form-item>

        <el-button
          type="primary"
          size="large"
          class="submit-btn"
          data-testid="login-submit"
          :loading="loading"
          @click="handleSubmit"
        >
          登录系统
        </el-button>
      </el-form>

      <div class="demo-hint">
        <span>默认管理员演示账号：<code>admin</code> / <code>Admin@123</code></span>
        <el-button link type="primary" size="small" @click="fillDemoAdmin">一键填入</el-button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.login-page {
  min-height: 100vh;
  display: flex;
  align-items: center;
  justify-content: center;
  background: linear-gradient(135deg, #0f172a 0%, #1e293b 55%, #1d4ed8 100%);
  padding: 20px;
}

.login-card {
  width: 100%;
  max-width: 420px;
  background: #ffffff;
  border-radius: 12px;
  padding: 32px;
  box-shadow: 0 24px 48px rgba(15, 23, 42, 0.35);
}

.login-header {
  text-align: center;
  margin-bottom: 24px;
}

.login-header h1 {
  margin: 0 0 8px;
  font-size: 22px;
  color: #0f172a;
}

.login-header p {
  margin: 0;
  font-size: 13px;
  color: #64748b;
}

.login-alert {
  margin-bottom: 16px;
}

.submit-btn {
  width: 100%;
  margin-top: 8px;
}

.demo-hint {
  margin-top: 20px;
  padding-top: 14px;
  border-top: 1px solid #e5e7eb;
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 12px;
  color: #6b7280;
}

.demo-hint code {
  background: #f1f5f9;
  padding: 2px 6px;
  border-radius: 4px;
  color: #0f172a;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/views/PlaceholderView.vue` 写入：

```vue
<script setup lang="ts">
import { computed } from 'vue'
import { useRoute, useRouter } from 'vue-router'

const route = useRoute()
const router = useRouter()

const title = computed(() => String(route.meta?.title || '功能建设中'))
const phaseNote = computed(() => String(route.meta?.phaseNote || '该页面将在阶段 7 交付。'))
</script>

<template>
  <div class="placeholder-wrap">
    <el-card class="placeholder-card" shadow="never">
      <el-empty :description="`${title} — ${phaseNote}`">
        <el-button type="primary" @click="router.push('/warehouse/modeler')">
          前往仓库建模器
        </el-button>
      </el-empty>
    </el-card>
  </div>
</template>

<style scoped>
.placeholder-wrap {
  padding: 24px;
}

.placeholder-card {
  max-width: 680px;
  margin: 40px auto;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/views/ForbiddenView.vue` 写入：

```vue
<script setup lang="ts">
import { useRouter } from 'vue-router'
import { DEFAULT_HOME_PATH } from '@/router/guards'

const router = useRouter()
</script>

<template>
  <div class="forbidden-page">
    <el-result icon="warning" title="403 无访问权限" sub-title="当前登录角色无权访问该页面，请联系系统管理员。">
      <template #extra>
        <el-button type="primary" @click="router.push(DEFAULT_HOME_PATH)">返回仓库建模器</el-button>
      </template>
    </el-result>
  </div>
</template>

<style scoped>
.forbidden-page {
  min-height: 60vh;
  display: flex;
  align-items: center;
  justify-content: center;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue` 写入初始容器（Task 7 将替换为完整建模器实现）：

```vue
<template>
  <div class="modeler-placeholder">仓库建模器加载中</div>
</template>
```

- [ ] **Step 4: 创建 `src/router/index.ts` 并更新 `src/App.vue`、`src/main.ts`、`src/__tests__/smoke.spec.ts`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/router/index.ts` 写入：

```ts
import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import AppShell from '@/components/layout/AppShell.vue'
import LoginView from '@/views/LoginView.vue'
import LayoutModelerView from '@/views/LayoutModelerView.vue'
import PlaceholderView from '@/views/PlaceholderView.vue'
import ForbiddenView from '@/views/ForbiddenView.vue'
import { DEFAULT_HOME_PATH, installAuthGuard } from './guards'

const routes: RouteRecordRaw[] = [
  {
    path: '/login',
    name: 'Login',
    component: LoginView,
    meta: { title: '登录', requiresAuth: false },
  },
  {
    path: '/',
    component: AppShell,
    redirect: DEFAULT_HOME_PATH,
    meta: { requiresAuth: true },
    children: [
      {
        path: 'dashboard',
        name: 'Dashboard',
        component: PlaceholderView,
        meta: { title: '仪表盘', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'], phaseNote: '仪表盘图表与统计指标将在阶段 7 实现。' },
      },
      {
        path: 'warehouse/modeler',
        name: 'LayoutModeler',
        component: LayoutModelerView,
        meta: { title: '仓库建模器', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'warehouse/monitor',
        name: 'LiveMonitor',
        component: PlaceholderView,
        meta: { title: '实时监控大屏', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'], phaseNote: '监控大屏实时动画与预约调试层将在阶段 7 实现。' },
      },
      {
        path: 'business/inbound',
        name: 'InboundOrders',
        component: PlaceholderView,
        meta: { title: '入库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/outbound',
        name: 'OutboundOrders',
        component: PlaceholderView,
        meta: { title: '出库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/moves',
        name: 'MoveOrders',
        component: PlaceholderView,
        meta: { title: '移库单管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'business/inventory',
        name: 'Inventory',
        component: PlaceholderView,
        meta: { title: '库存查询', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'operations/tasks',
        name: 'Tasks',
        component: PlaceholderView,
        meta: { title: '任务中心', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'operations/devices',
        name: 'Devices',
        component: PlaceholderView,
        meta: { title: '设备管理', requiresAuth: true, roles: ['Admin', 'Operator', 'Viewer'] },
      },
      {
        path: 'system/users',
        name: 'Users',
        component: PlaceholderView,
        meta: { title: '用户管理', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: 'system/roles',
        name: 'Roles',
        component: PlaceholderView,
        meta: { title: '角色权限', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: 'system/logs',
        name: 'OperationLogs',
        component: PlaceholderView,
        meta: { title: '操作日志', requiresAuth: true, roles: ['Admin'] },
      },
      {
        path: '403',
        name: 'Forbidden',
        component: ForbiddenView,
        meta: { title: '无权限', requiresAuth: true },
      },
    ],
  },
  {
    path: '/:pathMatch(.*)*',
    redirect: DEFAULT_HOME_PATH,
  },
]

const router = createRouter({
  history: createWebHistory(),
  routes,
})

installAuthGuard(router)

export default router
```

更新 `WcsDemoSolution/src/WcsDemo.Web/src/App.vue`：

```vue
<template>
  <router-view />
</template>
```

更新 `WcsDemoSolution/src/WcsDemo.Web/src/main.ts`：

```ts
import { createApp } from 'vue'
import { createPinia } from 'pinia'
import ElementPlus, { ElMessage } from 'element-plus'
import zhCn from 'element-plus/es/locale/lang/zh-cn'
import 'element-plus/dist/index.css'
import './styles/main.css'
import App from './App.vue'
import router from './router'
import { configureHttpAuth } from './api/http'
import { useAuthStore } from './stores/auth'

const app = createApp(App)
const pinia = createPinia()

app.use(pinia)
app.use(router)
app.use(ElementPlus, { locale: zhCn })

const authStore = useAuthStore(pinia)
configureHttpAuth({
  getToken: () => authStore.token,
  onUnauthorized: () => {
    authStore.logout()
    if (router.currentRoute.value.name !== 'Login') {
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
```

更新 `WcsDemoSolution/src/WcsDemo.Web/src/__tests__/smoke.spec.ts`：

```ts
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import App from '@/App.vue'

describe('脚手架冒烟测试', () => {
  it('能正确挂载根路由容器', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/', component: { template: '<div>WCS + WMS 就绪</div>' } }],
    })
    await router.push('/')
    await router.isReady()

    const wrapper = mount(App, { global: { plugins: [router] } })
    expect(wrapper.text()).toContain('WCS + WMS 就绪')
  })
})
```

- [ ] **Step 5: 运行全部测试与构建验证**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run; if ($LASTEXITCODE -eq 0) { npm run typecheck }; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: 全部测试通过、0 类型错误、0 lint 错误、打包成功。

- [ ] **Step 6: 提交 Task 4**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src
git commit -m "feat(web): 实现应用壳层、登录页、全量导航路由与 HTTP 权限拦截联动"
```

---
### Task 5: 布局校验引擎、演示模板生成器与建模器状态存储（含撤销/重做）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutTemplates.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutValidator.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutTemplates.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/layout.spec.ts`

**Interfaces:**
- Consumes: Task 2（`LayoutDraftModel`、`LayoutCellModel`、`LayoutDeviceModel`、`GridCellKind`、`DeviceKind`、`GRID_DIR`、`DIRECTION_LIST`、`clampConnectivityToBounds`、`defaultConnectivityForKind`、`getCurrentLayoutApi`、`listLayoutVersionsApi`、`getLayoutVersionApi`、`publishLayoutApi`、`rollbackLayoutApi`、`ApiError`）
- Produces:
  - `LayoutValidationIssue`、`cellKey(layer, row, column)`、`validateLayoutDraft(draft)`
  - `createStarterLayout(options?)`、`resizeLayoutDraft(draft, nextRows, nextCols, nextLayers)`、`nextAvailablePort(devices, kind)`、`nextDeviceId(devices, kind)`
  - `EditorTool`（`'select' | 'paint-location' | 'paint-aisle' | 'paint-charging' | 'paint-buffer' | 'paint-hoist' | 'fill-rect' | 'eraser' | 'connect'`）
  - `useLayoutStore()`：完整建模器状态、历史栈（`undo`/`redo`/`canUndo`/`canRedo`）、实时 `validationIssues` / `invalidCellKeys`、API 加载/发布/回滚与全部编辑动作

- [ ] **Step 1: 编写失败的单元测试（校验引擎、模板生成与尺寸变更、建模器 Store）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutValidator.spec.ts` 写入：

```ts
import { describe, it, expect } from 'vitest'
import { validateLayoutDraft } from '@/utils/layoutValidator'
import { createStarterLayout } from '@/utils/layoutTemplates'
import { GRID_DIR } from '@/utils/connectivityCodec'

describe('validateLayoutDraft 布局拓扑与设备校验', () => {
  it('标准演示模板通过全部 11 项校验无任何错误', () => {
    const draft = createStarterLayout()
    expect(validateLayoutDraft(draft)).toEqual([])
  })

  it('检测到单向不对称联通与越界联通', () => {
    const draft = createStarterLayout()
    const cell = draft.cells.find((c) => c.layer === 1 && c.row === 1 && c.column === 1)!
    cell.connectivity |= GRID_DIR.North // 指向网格外
    const neighbor = draft.cells.find((c) => c.layer === 1 && c.row === 1 && c.column === 2)!
    neighbor.connectivity &= ~GRID_DIR.West // 破坏与 (1,1) 的双向对称

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'CONNECTIVITY_OUT_OF_BOUNDS')).toBe(true)
    expect(issues.some((i) => i.code === 'CONNECTIVITY_ASYMMETRIC')).toBe(true)
  })

  it('检测到缺少充电桩、提升机与井道口不匹配及不可达库位', () => {
    const draft = createStarterLayout()
    // 移除第 1 层充电桩
    const chg = draft.cells.find((c) => c.layer === 1 && c.kind === 'ChargingStation')!
    chg.kind = 'Aisle'
    draft.chargingStations = draft.chargingStations.filter((s) => s.layer !== 1)

    // 破坏第 2 层 (1,1) 井道口
    const hoistCell = draft.cells.find((c) => c.layer === 2 && c.row === 1 && c.column === 1)!
    hoistCell.kind = 'Aisle'

    // 孤立第 1 层库位 (2,2) 使其不可达
    const iso = draft.cells.find((c) => c.layer === 1 && c.row === 2 && c.column === 2)!
    iso.connectivity = GRID_DIR.None
    for (const c of draft.cells.filter((x) => x.layer === 1)) {
      if (c.row === 1 && c.column === 2) c.connectivity &= ~GRID_DIR.South
      if (c.row === 3 && c.column === 2) c.connectivity &= ~GRID_DIR.North
      if (c.row === 2 && c.column === 1) c.connectivity &= ~GRID_DIR.East
      if (c.row === 2 && c.column === 3) c.connectivity &= ~GRID_DIR.West
    }

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'CHARGING_STATION_COUNT')).toBe(true)
    expect(issues.some((i) => i.code === 'LIFT_MISSING_HOIST_ACCESS')).toBe(true)
    expect(issues.some((i) => i.code === 'LOCATION_UNREACHABLE' && i.row === 2 && i.column === 2)).toBe(true)
  })

  it('检测到端口冲突、设备编号重复与穿梭车越界电量', () => {
    const draft = createStarterLayout()
    draft.devices[1].port = draft.devices[0].port
    draft.devices[0].initialBattery = 120

    const issues = validateLayoutDraft(draft)
    expect(issues.some((i) => i.code === 'DEVICE_PORT_DUPLICATE')).toBe(true)
    expect(issues.some((i) => i.code === 'DEVICE_BATTERY_INVALID')).toBe(true)
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/__tests__/layoutTemplates.spec.ts` 写入：

```ts
import { describe, it, expect } from 'vitest'
import { createStarterLayout, resizeLayoutDraft } from '@/utils/layoutTemplates'
import { validateLayoutDraft } from '@/utils/layoutValidator'

describe('layoutTemplates 模板与尺寸缩放', () => {
  it('生成的任意合法尺寸模板均能通过布局校验', () => {
    const d1 = createStarterLayout({ warehouseName: '测试仓', rows: 4, columns: 6, layers: 3 })
    expect(d1.cells).toHaveLength(4 * 6 * 3)
    expect(validateLayoutDraft(d1)).toEqual([])
  })

  it('扩缩尺寸后裁剪越界联通并补齐新层充电桩与井道口', () => {
    const base = createStarterLayout({ rows: 3, columns: 4, layers: 2 })
    const expanded = resizeLayoutDraft(base, 4, 5, 3)
    expect(expanded.cells).toHaveLength(4 * 5 * 3)
    expect(validateLayoutDraft(expanded)).toEqual([])
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/stores/__tests__/layout.spec.ts` 写入：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { setActivePinia, createPinia } from 'pinia'
import { useLayoutStore } from '@/stores/layout'
import { GRID_DIR } from '@/utils/connectivityCodec'
import * as layoutsApi from '@/api/layouts'
import { ApiError } from '@/types/api'

vi.mock('@/api/layouts', () => ({
  getCurrentLayoutApi: vi.fn(),
  listLayoutVersionsApi: vi.fn(),
  getLayoutVersionApi: vi.fn(),
  publishLayoutApi: vi.fn(),
  rollbackLayoutApi: vi.fn(),
}))

describe('useLayoutStore 建模器状态与操作', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
  })

  it('后端尚未发布布局（404）时自动降级初始化标准模板并标记未发布引导', async () => {
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockRejectedValue(new ApiError(404, '仓库尚未发布有效布局'))
    vi.mocked(layoutsApi.listLayoutVersionsApi).mockResolvedValue([])

    const store = useLayoutStore()
    await store.loadCurrentLayout()

    expect(store.isEmptyServerLayout).toBe(true)
    expect(store.draft.cells.length).toBeGreaterThan(0)
    expect(store.validationIssues).toEqual([])
  })

  it('支持切换相邻格双向联通与撤销/重做', () => {
    const store = useLayoutStore()
    store.initFromTemplate()

    const c1 = store.getCell(1, 2, 1)!
    const c2 = store.getCell(1, 2, 2)!
    const beforeHasEast = (c1.connectivity & GRID_DIR.East) !== 0

    store.toggleEdgeConnectivity(1, 2, 1, GRID_DIR.East)
    expect((store.getCell(1, 2, 1)!.connectivity & GRID_DIR.East) !== 0).toBe(!beforeHasEast)
    expect((store.getCell(1, 2, 2)!.connectivity & GRID_DIR.West) !== 0).toBe(!beforeHasEast)
    expect(store.canUndo).toBe(true)

    store.undo()
    expect((store.getCell(1, 2, 1)!.connectivity & GRID_DIR.East) !== 0).toBe(beforeHasEast)
    expect(store.canRedo).toBe(true)

    store.redo()
    expect((store.getCell(1, 2, 1)!.connectivity & GRID_DIR.East) !== 0).toBe(!beforeHasEast)
  })

  it('新增与移动提升机时自动跨全部层同步 HoistAccess 井道口格', () => {
    const store = useLayoutStore()
    store.initFromTemplate({ rows: 3, columns: 4, layers: 2 })

    const lift = store.addDevice('Lift', 1, 3, 2)
    expect(lift.port).toBe(5303)
    expect(store.getCell(1, 3, 2)?.kind).toBe('HoistAccess')
    expect(store.getCell(2, 3, 2)?.kind).toBe('HoistAccess')

    store.moveDevice(lift.deviceId, 1, 3, 1)
    expect(store.getCell(1, 3, 2)?.kind).toBe('Aisle')
    expect(store.getCell(2, 3, 2)?.kind).toBe('Aisle')
    expect(store.getCell(1, 3, 1)?.kind).toBe('HoistAccess')
    expect(store.getCell(2, 3, 1)?.kind).toBe('HoistAccess')
    expect(store.validationIssues).toEqual([])
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run -- src/utils/__tests__/layoutValidator.spec.ts src/utils/__tests__/layoutTemplates.spec.ts src/stores/__tests__/layout.spec.ts
```
Expected: FAIL（模块不存在）。

- [ ] **Step 3: 实现 `layoutValidator.ts` 与 `layoutTemplates.ts`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutValidator.ts` 写入：

```ts
import type { LayoutCellModel, LayoutDraftModel } from '@/types/layout'
import { ALL_GRID_DIRS, DIRECTION_LIST, GRID_DIR } from './connectivityCodec'

export interface LayoutValidationIssue {
  code: string
  message: string
  layer?: number
  row?: number
  column?: number
  deviceId?: string
}

export function cellKey(layer: number, row: number, column: number): string {
  return `${layer}:${row}:${column}`
}

export function validateLayoutDraft(draft: LayoutDraftModel): LayoutValidationIssue[] {
  const issues: LayoutValidationIssue[] = []
  const name = draft.warehouseName.trim()

  if (!name) {
    issues.push({ code: 'WAREHOUSE_NAME_EMPTY', message: '仓库名称不能为空' })
  } else if (name.length > 64) {
    issues.push({ code: 'WAREHOUSE_NAME_TOO_LONG', message: '仓库名称长度不能超过 64' })
  }

  if (draft.rows < 1 || draft.columns < 1 || draft.layers < 1) {
    issues.push({ code: 'WAREHOUSE_DIMENSIONS_INVALID', message: '仓库排/列/层必须大于 0' })
    return issues
  }

  const cellMap = new Map<string, LayoutCellModel>()
  for (const cell of draft.cells) {
    if ((cell.connectivity & ~ALL_GRID_DIRS) !== 0) {
      issues.push({
        code: 'CONNECTIVITY_INVALID',
        message: `网格联通方向非法：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
    }
    if (
      cell.layer < 1 ||
      cell.layer > draft.layers ||
      cell.row < 1 ||
      cell.row > draft.rows ||
      cell.column < 1 ||
      cell.column > draft.columns
    ) {
      issues.push({
        code: 'CELL_OUT_OF_BOUNDS',
        message: `网格坐标越界：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
      continue
    }
    const key = cellKey(cell.layer, cell.row, cell.column)
    if (cellMap.has(key)) {
      issues.push({
        code: 'CELL_DUPLICATE',
        message: `网格坐标重复：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
      continue
    }
    cellMap.set(key, cell)
  }

  const expectedCount = draft.rows * draft.columns * draft.layers
  if (cellMap.size !== expectedCount) {
    issues.push({
      code: 'CELL_INCOMPLETE',
      message: `网格数量必须完整覆盖全部单元格（期望 ${expectedCount}，实际 ${cellMap.size}）`,
    })
  }

  // 双向对称与边界校验
  for (const cell of cellMap.values()) {
    for (const dir of DIRECTION_LIST) {
      if ((cell.connectivity & dir.flag) === 0) continue
      const nRow = cell.row + dir.dRow
      const nCol = cell.column + dir.dCol
      if (nRow < 1 || nRow > draft.rows || nCol < 1 || nCol > draft.columns) {
        issues.push({
          code: 'CONNECTIVITY_OUT_OF_BOUNDS',
          message: `联通指向越界：L${cell.layer}-R${cell.row}-C${cell.column} 的 ${dir.label}`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
        continue
      }
      const neighbor = cellMap.get(cellKey(cell.layer, nRow, nCol))
      if (!neighbor || (neighbor.connectivity & dir.opposite) === 0) {
        issues.push({
          code: 'CONNECTIVITY_ASYMMETRIC',
          message: `联通不对称：L${cell.layer}-R${cell.row}-C${cell.column} 的 ${dir.label} 未与邻格双向互通`,
          layer: cell.layer,
          row: cell.row,
          column: cell.column,
        })
      }
    }
  }

  // 每层恰好 1 个充电桩 + 特殊格至少 1 向联通
  for (let layer = 1; layer <= draft.layers; layer++) {
    let stationCount = 0
    for (const cell of cellMap.values()) {
      if (cell.layer === layer && cell.kind === 'ChargingStation') {
        stationCount++
      }
    }
    if (stationCount !== 1) {
      issues.push({
        code: 'CHARGING_STATION_COUNT',
        message: `第 ${layer} 层必须恰好有 1 个充电桩，当前 ${stationCount} 个`,
        layer,
      })
    }
  }

  const stationCells: LayoutCellModel[] = []
  const bufferCells: LayoutCellModel[] = []
  for (const cell of cellMap.values()) {
    if (cell.kind === 'ChargingStation') stationCells.push(cell)
    if (cell.kind === 'Buffer') bufferCells.push(cell)

    if (
      (cell.kind === 'ChargingStation' || cell.kind === 'Buffer' || cell.kind === 'HoistAccess') &&
      cell.connectivity === GRID_DIR.None
    ) {
      issues.push({
        code: 'SPECIAL_CELL_DISCONNECTED',
        message: `特殊格必须至少有一个联通方向：L${cell.layer}-R${cell.row}-C${cell.column}`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
    }
  }

  // 充电桩清单校验
  if (draft.chargingStations.length > 0) {
    const codes = new Set<string>()
    const coords = new Set<string>()
    for (const st of draft.chargingStations) {
      const code = st.code.trim()
      if (!code || code.length > 32) {
        issues.push({
          code: 'STATION_CODE_INVALID',
          message: `充电桩编号非法（需 1–32 字符）：L${st.layer}-R${st.row}-C${st.column}`,
          layer: st.layer,
          row: st.row,
          column: st.column,
        })
      } else if (codes.has(code)) {
        issues.push({
          code: 'STATION_CODE_DUPLICATE',
          message: `充电桩编号重复：${code}`,
          layer: st.layer,
          row: st.row,
          column: st.column,
        })
      } else {
        codes.add(code)
      }

      const key = cellKey(st.layer, st.row, st.column)
      const cell = cellMap.get(key)
      if (!cell || cell.kind !== 'ChargingStation' || coords.has(key)) {
        issues.push({
          code: 'STATION_COORD_MISMATCH',
          message: `充电桩 ${code || '(空)'} 坐标 L${st.layer}-R${st.row}-C${st.column} 与网格不一致`,
          layer: st.layer,
          row: st.row,
          column: st.column,
        })
      } else {
        coords.add(key)
      }
    }
    if (draft.chargingStations.length !== stationCells.length) {
      issues.push({
        code: 'STATION_COUNT_MISMATCH',
        message: `充电桩清单数量（${draft.chargingStations.length}）与网格桩位数量（${stationCells.length}）不一致`,
      })
    }
  }

  // 缓冲位清单校验
  if (draft.buffers.length > 0) {
    const codes = new Set<string>()
    const coords = new Set<string>()
    for (const buf of draft.buffers) {
      const code = buf.code.trim()
      if (!code || code.length > 32) {
        issues.push({
          code: 'BUFFER_CODE_INVALID',
          message: `缓冲位编号非法（需 1–32 字符）：L${buf.layer}-R${buf.row}-C${buf.column}`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      } else if (codes.has(code)) {
        issues.push({
          code: 'BUFFER_CODE_DUPLICATE',
          message: `缓冲位编号重复：${code}`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      } else {
        codes.add(code)
      }

      if (!Number.isInteger(buf.capacity) || buf.capacity < 1) {
        issues.push({
          code: 'BUFFER_CAPACITY_INVALID',
          message: `缓冲位 ${code || '(空)'} 容量必须为大于 0 的整数`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      }

      const key = cellKey(buf.layer, buf.row, buf.column)
      const cell = cellMap.get(key)
      if (!cell || cell.kind !== 'Buffer' || coords.has(key)) {
        issues.push({
          code: 'BUFFER_COORD_MISMATCH',
          message: `缓冲位 ${code || '(空)'} 坐标 L${buf.layer}-R${buf.row}-C${buf.column} 与网格不一致`,
          layer: buf.layer,
          row: buf.row,
          column: buf.column,
        })
      } else {
        coords.add(key)
      }
    }
    if (draft.buffers.length !== bufferCells.length) {
      issues.push({
        code: 'BUFFER_COUNT_MISMATCH',
        message: `缓冲位清单数量（${draft.buffers.length}）与网格缓冲格数量（${bufferCells.length}）不一致`,
      })
    }
  }

  // 设备清单校验
  if (draft.devices.length === 0) {
    issues.push({ code: 'DEVICES_EMPTY', message: '布局未包含任何设备' })
  }

  const deviceIds = new Set<string>()
  const usedPorts = new Set<number>()
  const liftCoords = new Set<string>()

  for (const device of draft.devices) {
    const id = device.deviceId.trim()
    if (!id || id.length > 32) {
      issues.push({
        code: 'DEVICE_ID_INVALID',
        message: '设备编号不能为空且长度不超过 32',
        deviceId: device.deviceId,
      })
    } else if (deviceIds.has(id)) {
      issues.push({
        code: 'DEVICE_ID_DUPLICATE',
        message: `设备编号重复：${id}`,
        deviceId: id,
      })
    } else {
      deviceIds.add(id)
    }

    if (!Number.isInteger(device.port) || device.port < 1 || device.port > 65535) {
      issues.push({
        code: 'DEVICE_PORT_INVALID',
        message: `设备 ${id} 端口非法（1–65535）：${device.port}`,
        deviceId: id,
      })
    } else if (usedPorts.has(device.port)) {
      issues.push({
        code: 'DEVICE_PORT_DUPLICATE',
        message: `端口 ${device.port} 被多台设备占用`,
        deviceId: id,
      })
    } else {
      usedPorts.add(device.port)
    }

    if (
      device.layer < 1 ||
      device.layer > draft.layers ||
      device.row < 1 ||
      device.row > draft.rows ||
      device.column < 1 ||
      device.column > draft.columns
    ) {
      issues.push({
        code: 'DEVICE_OUT_OF_BOUNDS',
        message: `设备 ${id} 坐标越界：L${device.layer}-R${device.row}-C${device.column}`,
        layer: device.layer,
        row: device.row,
        column: device.column,
        deviceId: id,
      })
    }

    if (
      device.initialBattery !== null &&
      (!Number.isFinite(device.initialBattery) || device.initialBattery < 0 || device.initialBattery > 100)
    ) {
      issues.push({
        code: 'DEVICE_BATTERY_INVALID',
        message: `设备 ${id} 初始电量必须在 0–100 之间`,
        deviceId: id,
      })
    }

    if (device.kind === 'Lift') {
      const rcKey = `${device.row}:${device.column}`
      if (liftCoords.has(rcKey)) {
        issues.push({
          code: 'LIFT_COORD_DUPLICATE',
          message: `提升机 ${id} 与其他提升机占用同一井道坐标 R${device.row}-C${device.column}`,
          row: device.row,
          column: device.column,
          deviceId: id,
        })
      } else {
        liftCoords.add(rcKey)
      }

      for (let layer = 1; layer <= draft.layers; layer++) {
        const c = cellMap.get(cellKey(layer, device.row, device.column))
        if (!c || c.kind !== 'HoistAccess') {
          issues.push({
            code: 'LIFT_MISSING_HOIST_ACCESS',
            message: `提升机 ${id} 在 L${layer}-R${device.row}-C${device.column} 缺少井道口格`,
            layer,
            row: device.row,
            column: device.column,
            deviceId: id,
          })
        }
      }
    }
  }

  // 反向校验：每个 HoistAccess 格必须归属某台提升机
  for (const cell of cellMap.values()) {
    if (cell.kind === 'HoistAccess' && !liftCoords.has(`${cell.row}:${cell.column}`)) {
      issues.push({
        code: 'HOIST_ACCESS_ORPHAN',
        message: `井道口格 L${cell.layer}-R${cell.row}-C${cell.column} 无对应提升机`,
        layer: cell.layer,
        row: cell.row,
        column: cell.column,
      })
    }
  }

  // 空车视角 BFS 可达性校验（与 WmsLayoutValidator.ValidateReachability 一致）
  if (liftCoords.size > 0) {
    for (let layer = 1; layer <= draft.layers; layer++) {
      const starts: LayoutCellModel[] = []
      const locations: LayoutCellModel[] = []
      for (const cell of cellMap.values()) {
        if (cell.layer !== layer) continue
        if (cell.kind === 'HoistAccess') starts.push(cell)
        if (cell.kind === 'Location') locations.push(cell)
      }

      const visited = new Set<string>()
      const queue: LayoutCellModel[] = []
      for (const s of starts) {
        const key = cellKey(s.layer, s.row, s.column)
        if (!visited.has(key)) {
          visited.add(key)
          queue.push(s)
        }
      }

      while (queue.length > 0) {
        const cur = queue.shift()!
        for (const dir of DIRECTION_LIST) {
          if ((cur.connectivity & dir.flag) === 0) continue
          const nKey = cellKey(cur.layer, cur.row + dir.dRow, cur.column + dir.dCol)
          if (visited.has(nKey)) continue
          const next = cellMap.get(nKey)
          if (next) {
            visited.add(nKey)
            queue.push(next)
          }
        }
      }

      for (const loc of locations) {
        if (!visited.has(cellKey(loc.layer, loc.row, loc.column))) {
          issues.push({
            code: 'LOCATION_UNREACHABLE',
            message: `库位不可达：L${loc.layer}-R${loc.row}-C${loc.column} 无法从本层提升机井道口空车到达`,
            layer: loc.layer,
            row: loc.row,
            column: loc.column,
          })
        }
      }
    }
  }

  return issues
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/utils/layoutTemplates.ts` 写入：

```ts
import type {
  DeviceKind,
  GridCellKind,
  LayoutBufferModel,
  LayoutCellModel,
  LayoutChargingStationModel,
  LayoutDeviceModel,
  LayoutDraftModel,
} from '@/types/layout'
import { ALL_GRID_DIRS, clampConnectivityToBounds } from './connectivityCodec'
import { cellKey } from './layoutValidator'

export interface StarterLayoutOptions {
  warehouseName?: string
  rows?: number
  columns?: number
  layers?: number
}

const BASE_PORT_BY_KIND: Record<DeviceKind, number> = {
  Shuttle: 5101,
  Conveyor: 5201,
  Lift: 5301,
}

const PREFIX_BY_KIND: Record<DeviceKind, string> = {
  Shuttle: 'SHUTTLE',
  Conveyor: 'CONVEYOR',
  Lift: 'LIFT',
}

export function nextAvailablePort(devices: readonly LayoutDeviceModel[], kind: DeviceKind): number {
  const used = new Set(devices.map((d) => d.port))
  let port = BASE_PORT_BY_KIND[kind]
  while (used.has(port)) {
    port++
  }
  return port
}

export function nextDeviceId(devices: readonly LayoutDeviceModel[], kind: DeviceKind): string {
  const prefix = PREFIX_BY_KIND[kind]
  const used = new Set(devices.map((d) => d.deviceId))
  let idx = 1
  while (used.has(`${prefix}-${String(idx).padStart(2, '0')}`)) {
    idx++
  }
  return `${prefix}-${String(idx).padStart(2, '0')}`
}

export function createStarterLayout(options?: StarterLayoutOptions): LayoutDraftModel {
  const warehouseName = options?.warehouseName?.trim() || '智能立库主仓'
  const rows = Math.max(2, Math.floor(options?.rows ?? 3))
  const columns = Math.max(3, Math.floor(options?.columns ?? 4))
  const layers = Math.max(1, Math.floor(options?.layers ?? 2))

  const cells: LayoutCellModel[] = []
  const chargingStations: LayoutChargingStationModel[] = []
  const buffers: LayoutBufferModel[] = []

  const chargeCol = Math.max(2, columns - 1)
  const bufferCol = Math.max(2, columns - 1)

  for (let layer = 1; layer <= layers; layer++) {
    for (let row = 1; row <= rows; row++) {
      for (let col = 1; col <= columns; col++) {
        let kind: GridCellKind = 'Location'

        if (row === 1) {
          if (col === 1 || col === columns) {
            kind = 'HoistAccess'
          } else if (col === chargeCol) {
            kind = 'ChargingStation'
          } else {
            kind = 'Aisle'
          }
        } else if (rows >= 3 && row === rows) {
          kind = col === bufferCol ? 'Buffer' : 'Aisle'
        } else if (rows === 2 && row === 2 && col === bufferCol) {
          kind = 'Buffer'
        }

        const connectivity = clampConnectivityToBounds(ALL_GRID_DIRS, row, col, rows, columns)
        cells.push({ layer, row, column: col, kind, connectivity })

        if (kind === 'ChargingStation') {
          chargingStations.push({ code: `CHG-L${layer}`, layer, row, column: col })
        } else if (kind === 'Buffer') {
          buffers.push({
            code: `BUF-L${layer}-R${row}-C${col}`,
            layer,
            row,
            column: col,
            capacity: 1,
          })
        }
      }
    }
  }

  const devices: LayoutDeviceModel[] = [
    {
      deviceId: 'SHUTTLE-01',
      kind: 'Shuttle',
      port: 5101,
      row: Math.min(2, rows),
      column: 1,
      layer: 1,
      initialBattery: 85,
    },
    {
      deviceId: 'SHUTTLE-02',
      kind: 'Shuttle',
      port: 5102,
      row: Math.min(2, rows),
      column: columns,
      layer: 1,
      initialBattery: 85,
    },
    {
      deviceId: 'CONVEYOR-01',
      kind: 'Conveyor',
      port: 5201,
      row: 1,
      column: 1,
      layer: 1,
      initialBattery: null,
    },
    {
      deviceId: 'LIFT-01',
      kind: 'Lift',
      port: 5301,
      row: 1,
      column: 1,
      layer: 1,
      initialBattery: null,
    },
    {
      deviceId: 'LIFT-02',
      kind: 'Lift',
      port: 5302,
      row: 1,
      column: columns,
      layer: 1,
      initialBattery: null,
    },
  ]

  return {
    warehouseName,
    rows,
    columns,
    layers,
    cells,
    devices,
    chargingStations,
    buffers,
  }
}

export function resizeLayoutDraft(
  draft: LayoutDraftModel,
  nextRows: number,
  nextCols: number,
  nextLayers: number,
): LayoutDraftModel {
  const rows = Math.max(1, Math.floor(nextRows))
  const columns = Math.max(1, Math.floor(nextCols))
  const layers = Math.max(1, Math.floor(nextLayers))

  const oldMap = new Map<string, LayoutCellModel>()
  for (const c of draft.cells) {
    oldMap.set(cellKey(c.layer, c.row, c.column), c)
  }

  const keptDevices = draft.devices
    .filter((d) => d.row <= rows && d.column <= columns && d.layer <= layers)
    .map((d) => ({ ...d }))

  const liftCoordSet = new Set(
    keptDevices.filter((d) => d.kind === 'Lift').map((d) => `${d.row}:${d.column}`),
  )

  const newCells: LayoutCellModel[] = []
  for (let layer = 1; layer <= layers; layer++) {
    for (let row = 1; row <= rows; row++) {
      for (let col = 1; col <= columns; col++) {
        const existing = oldMap.get(cellKey(layer, row, col))
        const isLiftShaft = liftCoordSet.has(`${row}:${col}`)
        let kind: GridCellKind = existing ? existing.kind : 'Location'
        if (isLiftShaft) {
          kind = 'HoistAccess'
        } else if (kind === 'HoistAccess') {
          kind = 'Aisle'
        }

        const rawConn = existing ? existing.connectivity : ALL_GRID_DIRS
        const connectivity = clampConnectivityToBounds(rawConn, row, col, rows, columns)
        newCells.push({ layer, row, column: col, kind, connectivity })
      }
    }
  }

  // 对新增格与相邻已有格做对称联通修补
  const newMap = new Map<string, LayoutCellModel>()
  for (const c of newCells) newMap.set(cellKey(c.layer, c.row, c.column), c)

  for (const c of newCells) {
    const east = newMap.get(cellKey(c.layer, c.row, c.column + 1))
    if (east) {
      const hasE = (c.connectivity & 2) !== 0
      const hasW = (east.connectivity & 8) !== 0
      if (hasE !== hasW) {
        c.connectivity |= 2
        east.connectivity |= 8
      }
    }
    const south = newMap.get(cellKey(c.layer, c.row + 1, c.column))
    if (south) {
      const hasS = (c.connectivity & 4) !== 0
      const hasN = (south.connectivity & 1) !== 0
      if (hasS !== hasN) {
        c.connectivity |= 4
        south.connectivity |= 1
      }
    }
  }

  // 确保每层恰好 1 个充电桩
  for (let layer = 1; layer <= layers; layer++) {
    const layerCells = newCells.filter((c) => c.layer === layer)
    const stations = layerCells.filter((c) => c.kind === 'ChargingStation')
    if (stations.length === 0) {
      const candidate =
        layerCells.find((c) => c.kind === 'Aisle') ??
        layerCells.find((c) => c.kind !== 'HoistAccess') ??
        layerCells[0]
      if (candidate) {
        candidate.kind = 'ChargingStation'
      }
    } else if (stations.length > 1) {
      for (let i = 1; i < stations.length; i++) {
        stations[i].kind = 'Aisle'
      }
    }
  }

  const oldStationByKey = new Map(
    draft.chargingStations.map((s) => [cellKey(s.layer, s.row, s.column), s]),
  )
  const oldBufferByKey = new Map(draft.buffers.map((b) => [cellKey(b.layer, b.row, b.column), b]))

  const chargingStations: LayoutChargingStationModel[] = newCells
    .filter((c) => c.kind === 'ChargingStation')
    .map((c) => {
      const old = oldStationByKey.get(cellKey(c.layer, c.row, c.column))
      return old ? { ...old } : { code: `CHG-L${c.layer}`, layer: c.layer, row: c.row, column: c.column }
    })

  const buffers: LayoutBufferModel[] = newCells
    .filter((c) => c.kind === 'Buffer')
    .map((c) => {
      const old = oldBufferByKey.get(cellKey(c.layer, c.row, c.column))
      return old
        ? { ...old }
        : {
            code: `BUF-L${c.layer}-R${c.row}-C${c.column}`,
            layer: c.layer,
            row: c.row,
            column: c.column,
            capacity: 1,
          }
    })

  return {
    warehouseName: draft.warehouseName,
    rows,
    columns,
    layers,
    cells: newCells,
    devices: keptDevices,
    chargingStations,
    buffers,
  }
}
```

- [ ] **Step 4: 实现建模器状态存储 `src/stores/layout.ts`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/stores/layout.ts` 写入：

```ts
import { computed, ref } from 'vue'
import { defineStore } from 'pinia'
import {
  getCurrentLayoutApi,
  getLayoutVersionApi,
  listLayoutVersionsApi,
  publishLayoutApi,
  rollbackLayoutApi,
} from '@/api/layouts'
import { ApiError } from '@/types/api'
import type {
  DeviceKind,
  GridCellKind,
  LayoutBufferModel,
  LayoutCellModel,
  LayoutChargingStationModel,
  LayoutDeviceModel,
  LayoutDraftModel,
  LayoutVersionSummary,
} from '@/types/layout'
import {
  ALL_GRID_DIRS,
  clampConnectivityToBounds,
  defaultConnectivityForKind,
  directionDelta,
  DIRECTION_LIST,
  oppositeDirection,
} from '@/utils/connectivityCodec'
import { cellKey, validateLayoutDraft, type LayoutValidationIssue } from '@/utils/layoutValidator'
import {
  createStarterLayout,
  nextAvailablePort,
  nextDeviceId,
  resizeLayoutDraft,
  type StarterLayoutOptions,
} from '@/utils/layoutTemplates'

export type EditorTool =
  | 'select'
  | 'paint-location'
  | 'paint-aisle'
  | 'paint-charging'
  | 'paint-buffer'
  | 'paint-hoist'
  | 'fill-rect'
  | 'eraser'
  | 'connect'

export interface SelectedCellCoord {
  layer: number
  row: number
  column: number
}

const MAX_HISTORY = 50

function cloneDraft(draft: LayoutDraftModel): LayoutDraftModel {
  return {
    warehouseName: draft.warehouseName,
    rows: draft.rows,
    columns: draft.columns,
    layers: draft.layers,
    cells: draft.cells.map((c) => ({ ...c })),
    devices: draft.devices.map((d) => ({ ...d })),
    chargingStations: draft.chargingStations.map((s) => ({ ...s })),
    buffers: draft.buffers.map((b) => ({ ...b })),
  }
}

export const useLayoutStore = defineStore('layout', () => {
  const draft = ref<LayoutDraftModel>(createStarterLayout())
  const activeLayer = ref(1)
  const activeTool = ref<EditorTool>('select')
  const fillCellKind = ref<GridCellKind>('Location')
  const autoSyncSymmetry = ref(true)
  const selectedCell = ref<SelectedCellCoord | null>(null)
  const selectedDeviceId = ref<string | null>(null)

  const loading = ref(false)
  const publishing = ref(false)
  const dirty = ref(false)
  const isEmptyServerLayout = ref(false)
  const currentPublishedVersion = ref<number | null>(null)
  const publishedAt = ref<string | null>(null)
  const versions = ref<LayoutVersionSummary[]>([])

  const undoStack = ref<LayoutDraftModel[]>([])
  const redoStack = ref<LayoutDraftModel[]>([])

  const cellIndex = computed(() => {
    const map = new Map<string, LayoutCellModel>()
    for (const c of draft.value.cells) {
      map.set(cellKey(c.layer, c.row, c.column), c)
    }
    return map
  })

  const activeLayerCells = computed(() =>
    draft.value.cells.filter((c) => c.layer === activeLayer.value),
  )

  const activeLayerDevices = computed(() =>
    draft.value.devices.filter((d) => d.kind === 'Lift' || d.layer === activeLayer.value),
  )

  const validationIssues = computed<LayoutValidationIssue[]>(() => validateLayoutDraft(draft.value))

  const invalidCellKeys = computed(() => {
    const set = new Set<string>()
    for (const issue of validationIssues.value) {
      if (issue.layer && issue.row && issue.column) {
        set.add(cellKey(issue.layer, issue.row, issue.column))
      }
    }
    return set
  })

  const canUndo = computed(() => undoStack.value.length > 0)
  const canRedo = computed(() => redoStack.value.length > 0)

  const selectedCellModel = computed<LayoutCellModel | null>(() => {
    if (!selectedCell.value) return null
    return (
      cellIndex.value.get(
        cellKey(selectedCell.value.layer, selectedCell.value.row, selectedCell.value.column),
      ) ?? null
    )
  })

  const selectedDeviceModel = computed<LayoutDeviceModel | null>(() => {
    if (!selectedDeviceId.value) return null
    return draft.value.devices.find((d) => d.deviceId === selectedDeviceId.value) ?? null
  })

  function getCell(layer: number, row: number, column: number): LayoutCellModel | undefined {
    return cellIndex.value.get(cellKey(layer, row, column))
  }

  function pushHistory(): void {
    undoStack.value.push(cloneDraft(draft.value))
    if (undoStack.value.length > MAX_HISTORY) {
      undoStack.value.shift()
    }
    redoStack.value = []
    dirty.value = true
  }

  function resetHistory(): void {
    undoStack.value = []
    redoStack.value = []
  }

  function syncSpecialMetadata(): void {
    const oldStations = new Map(
      draft.value.chargingStations.map((s) => [cellKey(s.layer, s.row, s.column), s]),
    )
    const oldBuffers = new Map(
      draft.value.buffers.map((b) => [cellKey(b.layer, b.row, b.column), b]),
    )

    const nextStations: LayoutChargingStationModel[] = []
    const nextBuffers: LayoutBufferModel[] = []

    for (const c of draft.value.cells) {
      const k = cellKey(c.layer, c.row, c.column)
      if (c.kind === 'ChargingStation') {
        const existing = oldStations.get(k)
        nextStations.push(
          existing ? { ...existing } : { code: `CHG-L${c.layer}`, layer: c.layer, row: c.row, column: c.column },
        )
      } else if (c.kind === 'Buffer') {
        const existing = oldBuffers.get(k)
        nextBuffers.push(
          existing
            ? { ...existing }
            : {
                code: `BUF-L${c.layer}-R${c.row}-C${c.column}`,
                layer: c.layer,
                row: c.row,
                column: c.column,
                capacity: 1,
              },
        )
      }
    }

    draft.value.chargingStations = nextStations
    draft.value.buffers = nextBuffers
  }

  function syncNeighborsForCell(cell: LayoutCellModel): void {
    if (!autoSyncSymmetry.value) return
    for (const dir of DIRECTION_LIST) {
      const neighbor = draft.value.cells.find(
        (c) =>
          c.layer === cell.layer &&
          c.row === cell.row + dir.dRow &&
          c.column === cell.column + dir.dCol,
      )
      if (!neighbor) continue
      const enabled = (cell.connectivity & dir.flag) !== 0
      if (enabled) {
        neighbor.connectivity |= dir.opposite
      } else {
        neighbor.connectivity &= ~dir.opposite
      }
    }
  }

  function applyCellKindInternal(cell: LayoutCellModel, kind: GridCellKind, resetConnectivity = true): void {
    cell.kind = kind
    if (resetConnectivity) {
      cell.connectivity = defaultConnectivityForKind(
        kind,
        cell.row,
        cell.column,
        draft.value.rows,
        draft.value.columns,
      )
      syncNeighborsForCell(cell)
    }
  }

  function selectCell(coord: SelectedCellCoord | null): void {
    selectedCell.value = coord
    if (coord) {
      selectedDeviceId.value = null
      activeLayer.value = coord.layer
    }
  }

  function selectDevice(deviceId: string | null): void {
    selectedDeviceId.value = deviceId
    if (deviceId) {
      selectedCell.value = null
      const dev = draft.value.devices.find((d) => d.deviceId === deviceId)
      if (dev && dev.kind !== 'Lift') {
        activeLayer.value = dev.layer
      }
    }
  }

  function setWarehouseName(name: string): void {
    pushHistory()
    draft.value.warehouseName = name
  }

  function initFromTemplate(options?: StarterLayoutOptions): void {
    pushHistory()
    draft.value = createStarterLayout(options)
    activeLayer.value = 1
    selectedCell.value = null
    selectedDeviceId.value = null
  }

  function resizeWarehouse(rows: number, columns: number, layers: number): void {
    pushHistory()
    draft.value = resizeLayoutDraft(draft.value, rows, columns, layers)
    activeLayer.value = Math.min(activeLayer.value, draft.value.layers)
    selectedCell.value = null
    selectedDeviceId.value = null
  }

  function paintCell(layer: number, row: number, column: number, kind: GridCellKind): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell || cell.kind === kind) return
    pushHistory()
    applyCellKindInternal(cell, kind, true)
    syncSpecialMetadata()
  }

  function batchFillRect(
    layer: number,
    r1: number,
    c1: number,
    r2: number,
    c2: number,
    kind: GridCellKind,
  ): void {
    const minR = Math.max(1, Math.min(r1, r2))
    const maxR = Math.min(draft.value.rows, Math.max(r1, r2))
    const minC = Math.max(1, Math.min(c1, c2))
    const maxC = Math.min(draft.value.columns, Math.max(c1, c2))

    pushHistory()
    for (let r = minR; r <= maxR; r++) {
      for (let c = minC; c <= maxC; c++) {
        const cell = draft.value.cells.find((x) => x.layer === layer && x.row === r && x.column === c)
        if (cell) {
          applyCellKindInternal(cell, kind, true)
        }
      }
    }
    syncSpecialMetadata()
  }

  function eraseCell(layer: number, row: number, column: number): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell) return
    pushHistory()
    cell.kind = 'Location'
    cell.connectivity = defaultConnectivityForKind(
      'Location',
      row,
      column,
      draft.value.rows,
      draft.value.columns,
    )
    syncNeighborsForCell(cell)
    syncSpecialMetadata()
  }

  function toggleEdgeConnectivity(layer: number, row: number, column: number, dirFlag: number): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell) return
    const { dRow, dCol } = directionDelta(dirFlag)
    const nRow = row + dRow
    const nCol = column + dCol
    const neighbor = draft.value.cells.find(
      (c) => c.layer === layer && c.row === nRow && c.column === nCol,
    )
    if (!neighbor) return

    pushHistory()
    const enabled = (cell.connectivity & dirFlag) !== 0
    if (enabled) {
      cell.connectivity &= ~dirFlag
      if (autoSyncSymmetry.value) {
        neighbor.connectivity &= ~oppositeDirection(dirFlag)
      }
    } else {
      cell.connectivity |= dirFlag
      if (autoSyncSymmetry.value) {
        neighbor.connectivity |= oppositeDirection(dirFlag)
      }
    }
  }

  function setCellConnectivity(layer: number, row: number, column: number, nextMask: number): void {
    const cell = draft.value.cells.find(
      (c) => c.layer === layer && c.row === row && c.column === column,
    )
    if (!cell) return
    pushHistory()
    cell.connectivity = clampConnectivityToBounds(
      nextMask,
      row,
      column,
      draft.value.rows,
      draft.value.columns,
    )
    syncNeighborsForCell(cell)
  }

  function updateStationMeta(layer: number, row: number, column: number, code: string): void {
    const station = draft.value.chargingStations.find(
      (s) => s.layer === layer && s.row === row && s.column === column,
    )
    if (!station) return
    pushHistory()
    station.code = code
  }

  function updateBufferMeta(
    layer: number,
    row: number,
    column: number,
    patch: Partial<Pick<LayoutBufferModel, 'code' | 'capacity'>>,
  ): void {
    const buf = draft.value.buffers.find(
      (b) => b.layer === layer && b.row === row && b.column === column,
    )
    if (!buf) return
    pushHistory()
    if (patch.code !== undefined) buf.code = patch.code
    if (patch.capacity !== undefined) buf.capacity = patch.capacity
  }

  function setLiftShaftCells(row: number, column: number, kind: 'HoistAccess' | 'Aisle'): void {
    for (let layer = 1; layer <= draft.value.layers; layer++) {
      const cell = draft.value.cells.find(
        (c) => c.layer === layer && c.row === row && c.column === column,
      )
      if (!cell) continue
      cell.kind = kind
      if (kind === 'HoistAccess' && cell.connectivity === 0) {
        cell.connectivity = clampConnectivityToBounds(
          ALL_GRID_DIRS,
          row,
          column,
          draft.value.rows,
          draft.value.columns,
        )
        syncNeighborsForCell(cell)
      }
    }
    syncSpecialMetadata()
  }

  function addDevice(kind: DeviceKind, layer?: number, row?: number, column?: number): LayoutDeviceModel {
    pushHistory()
    const targetLayer = kind === 'Lift' ? 1 : (layer ?? activeLayer.value)
    const targetRow = Math.min(Math.max(1, row ?? 1), draft.value.rows)
    const targetCol = Math.min(Math.max(1, column ?? 1), draft.value.columns)

    const device: LayoutDeviceModel = {
      deviceId: nextDeviceId(draft.value.devices, kind),
      kind,
      port: nextAvailablePort(draft.value.devices, kind),
      row: targetRow,
      column: targetCol,
      layer: targetLayer,
      initialBattery: kind === 'Shuttle' ? 85 : null,
    }
    draft.value.devices.push(device)

    if (kind === 'Lift') {
      setLiftShaftCells(targetRow, targetCol, 'HoistAccess')
    }
    selectedDeviceId.value = device.deviceId
    selectedCell.value = null
    return device
  }

  function moveDevice(deviceId: string, layer: number, row: number, column: number): void {
    const device = draft.value.devices.find((d) => d.deviceId === deviceId)
    if (!device) return
    if (
      row < 1 ||
      row > draft.value.rows ||
      column < 1 ||
      column > draft.value.columns ||
      layer < 1 ||
      layer > draft.value.layers
    ) {
      return
    }
    if (device.row === row && device.column === column && (device.kind === 'Lift' || device.layer === layer)) {
      return
    }

    pushHistory()
    const oldRow = device.row
    const oldCol = device.column
    device.row = row
    device.column = column
    if (device.kind !== 'Lift') {
      device.layer = layer
    } else {
      const otherLiftAtOld = draft.value.devices.some(
        (d) => d.kind === 'Lift' && d.deviceId !== deviceId && d.row === oldRow && d.column === oldCol,
      )
      if (!otherLiftAtOld) {
        setLiftShaftCells(oldRow, oldCol, 'Aisle')
      }
      setLiftShaftCells(row, column, 'HoistAccess')
    }
  }

  function updateDevice(
    deviceId: string,
    patch: Partial<Pick<LayoutDeviceModel, 'deviceId' | 'port' | 'row' | 'column' | 'layer' | 'initialBattery'>>,
  ): void {
    const device = draft.value.devices.find((d) => d.deviceId === deviceId)
    if (!device) return

    const oldRow = device.row
    const oldCol = device.column
    pushHistory()

    if (patch.deviceId !== undefined) device.deviceId = patch.deviceId
    if (patch.port !== undefined) device.port = patch.port
    if (patch.row !== undefined) device.row = patch.row
    if (patch.column !== undefined) device.column = patch.column
    if (patch.layer !== undefined) device.layer = patch.layer
    if (patch.initialBattery !== undefined) device.initialBattery = patch.initialBattery

    if (device.kind === 'Lift' && (device.row !== oldRow || device.column !== oldCol)) {
      const otherLiftAtOld = draft.value.devices.some(
        (d) => d.kind === 'Lift' && d.deviceId !== device.deviceId && d.row === oldRow && d.column === oldCol,
      )
      if (!otherLiftAtOld) {
        setLiftShaftCells(oldRow, oldCol, 'Aisle')
      }
      setLiftShaftCells(device.row, device.column, 'HoistAccess')
    }

    if (selectedDeviceId.value === deviceId && patch.deviceId) {
      selectedDeviceId.value = patch.deviceId
    }
  }

  function removeDevice(deviceId: string): void {
    const idx = draft.value.devices.findIndex((d) => d.deviceId === deviceId)
    if (idx < 0) return
    pushHistory()
    const [removed] = draft.value.devices.splice(idx, 1)
    if (removed.kind === 'Lift') {
      const otherLift = draft.value.devices.some(
        (d) => d.kind === 'Lift' && d.row === removed.row && d.column === removed.column,
      )
      if (!otherLift) {
        setLiftShaftCells(removed.row, removed.column, 'Aisle')
      }
    }
    if (selectedDeviceId.value === deviceId) {
      selectedDeviceId.value = null
    }
  }

  function copyLayerToOthers(sourceLayer: number): void {
    const sourceCells = draft.value.cells.filter((c) => c.layer === sourceLayer)
    if (sourceCells.length === 0) return
    pushHistory()
    for (let layer = 1; layer <= draft.value.layers; layer++) {
      if (layer === sourceLayer) continue
      for (const src of sourceCells) {
        const target = draft.value.cells.find(
          (c) => c.layer === layer && c.row === src.row && c.column === src.column,
        )
        if (target) {
          target.kind = src.kind
          target.connectivity = src.connectivity
        }
      }
    }
    syncSpecialMetadata()
  }

  function undo(): void {
    const prev = undoStack.value.pop()
    if (!prev) return
    redoStack.value.push(cloneDraft(draft.value))
    draft.value = prev
    dirty.value = true
  }

  function redo(): void {
    const next = redoStack.value.pop()
    if (!next) return
    undoStack.value.push(cloneDraft(draft.value))
    draft.value = next
    dirty.value = true
  }

  async function refreshVersions(): Promise<void> {
    versions.value = await listLayoutVersionsApi()
  }

  async function loadCurrentLayout(): Promise<void> {
    loading.value = true
    try {
      const current = await getCurrentLayoutApi()
      draft.value = cloneDraft(current)
      currentPublishedVersion.value = current.currentVersionNumber
      publishedAt.value = current.publishedAt
      isEmptyServerLayout.value = false
      activeLayer.value = 1
      selectedCell.value = null
      selectedDeviceId.value = null
      dirty.value = false
      resetHistory()
      await refreshVersions()
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) {
        draft.value = createStarterLayout()
        currentPublishedVersion.value = null
        publishedAt.value = null
        isEmptyServerLayout.value = true
        activeLayer.value = 1
        dirty.value = false
        resetHistory()
        versions.value = []
      } else {
        throw err
      }
    } finally {
      loading.value = false
    }
  }

  async function loadVersion(versionNumber: number): Promise<void> {
    loading.value = true
    try {
      const target = await getLayoutVersionApi(versionNumber)
      pushHistory()
      draft.value = cloneDraft(target)
      activeLayer.value = 1
      selectedCell.value = null
      selectedDeviceId.value = null
    } finally {
      loading.value = false
    }
  }

  async function publishCurrentDraft(): Promise<void> {
    publishing.value = true
    try {
      const published = await publishLayoutApi(draft.value)
      draft.value = cloneDraft(published)
      currentPublishedVersion.value = published.currentVersionNumber
      publishedAt.value = published.publishedAt
      isEmptyServerLayout.value = false
      dirty.value = false
      resetHistory()
      await refreshVersions()
    } finally {
      publishing.value = false
    }
  }

  async function rollbackToVersion(versionNumber: number): Promise<void> {
    publishing.value = true
    try {
      const rolled = await rollbackLayoutApi(versionNumber)
      draft.value = cloneDraft(rolled)
      currentPublishedVersion.value = rolled.currentVersionNumber
      publishedAt.value = rolled.publishedAt
      isEmptyServerLayout.value = false
      dirty.value = false
      activeLayer.value = 1
      selectedCell.value = null
      selectedDeviceId.value = null
      resetHistory()
      await refreshVersions()
    } finally {
      publishing.value = false
    }
  }

  return {
    draft,
    activeLayer,
    activeTool,
    fillCellKind,
    autoSyncSymmetry,
    selectedCell,
    selectedDeviceId,
    loading,
    publishing,
    dirty,
    isEmptyServerLayout,
    currentPublishedVersion,
    publishedAt,
    versions,
    activeLayerCells,
    activeLayerDevices,
    validationIssues,
    invalidCellKeys,
    canUndo,
    canRedo,
    selectedCellModel,
    selectedDeviceModel,
    getCell,
    selectCell,
    selectDevice,
    setWarehouseName,
    initFromTemplate,
    resizeWarehouse,
    paintCell,
    batchFillRect,
    eraseCell,
    toggleEdgeConnectivity,
    setCellConnectivity,
    updateStationMeta,
    updateBufferMeta,
    addDevice,
    moveDevice,
    updateDevice,
    removeDevice,
    copyLayerToOthers,
    undo,
    redo,
    refreshVersions,
    loadCurrentLayout,
    loadVersion,
    publishCurrentDraft,
    rollbackToVersion,
  }
})
```

- [ ] **Step 5: 运行测试与静态检查**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run; if ($LASTEXITCODE -eq 0) { npm run typecheck }; if ($LASTEXITCODE -eq 0) { npm run lint }
```
Expected: 全部测试通过、0 类型错误、0 lint 错误。

- [ ] **Step 6: 提交 Task 5**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src
git commit -m "feat(web): 实现布局校验引擎、演示模板生成与建模器 Pinia 状态管理"
```

---
### Task 6: 可复用 2D Konva 仓库画布组件（建模与监控双模式共用）

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/geometry.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/geometry.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts`

**Interfaces:**
- Consumes: Task 2（`LayoutCellModel`、`LayoutDeviceModel`、`DeviceKind`、`GRID_DIR`、`DIRECTION_LIST`）、Task 5（`EditorTool`、`SelectedCellCoord`、`cellKey`）
- Produces:
  - `CanvasMode`（`'editor' | 'monitor'`）、`CanvasLocationOverlay`、`CanvasLiveDevice`、`CanvasReservationOverlay`、`CanvasViewport`
  - `CELL_SIZE`、`GRID_PADDING`、`cellRect(row, col)`、`pixelToCell(x, y, rows, cols)`、`pixelToEdge(x, y, rows, cols)`、`computeFitViewport(containerW, containerH, rows, cols)`、`screenToWorld(clientX, clientY, containerRect, viewport)`
  - `WarehouseCanvas.vue`：
    - Props：`mode`、`rows`、`columns`、`layer`、`cells`、`devices`、`tool`、`selectedCell`、`selectedDeviceId`、`invalidCellKeys`、`readOnly`、`locationOverlays`（阶段 7 复用）、`liveDevices`（阶段 7 复用）、`reservations`（阶段 7 复用）、`showReservations`（阶段 7 复用）
    - Emits：`select-cell`、`select-device`、`paint-cell`、`erase-cell`、`batch-fill`、`toggle-edge`、`move-device`、`drop-new-device`

- [ ] **Step 1: 编写失败的单元测试（画布几何命中测试 + 组件挂载/缩放/拖放事件测试）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/geometry.spec.ts` 写入：

```ts
import { describe, it, expect } from 'vitest'
import {
  CELL_SIZE,
  GRID_PADDING,
  cellRect,
  pixelToCell,
  pixelToEdge,
  computeFitViewport,
} from '@/components/warehouse-canvas/geometry'
import { GRID_DIR } from '@/utils/connectivityCodec'

describe('warehouse-canvas 几何坐标与命中计算', () => {
  it('cellRect 与 pixelToCell 互逆且忽略画布外坐标', () => {
    const rect = cellRect(2, 3)
    expect(pixelToCell(rect.x + rect.width / 2, rect.y + rect.height / 2, 3, 4)).toEqual({
      row: 2,
      column: 3,
    })
    expect(pixelToCell(5, 5, 3, 4)).toBeNull()
    expect(pixelToCell(GRID_PADDING + CELL_SIZE * 5, GRID_PADDING + 10, 3, 4)).toBeNull()
  })

  it('pixelToEdge 精准识别相邻格公共边（东边与南边）', () => {
    const r1c1 = cellRect(1, 1)
    // 点击 (1,1) 右边界附近（与 (1,2) 公共边）
    const eastEdge = pixelToEdge(r1c1.x + r1c1.width - 2, r1c1.y + r1c1.height / 2, 3, 4)
    expect(eastEdge).toEqual({ row: 1, column: 1, direction: GRID_DIR.East })

    // 点击 (1,1) 下边界附近（与 (2,1) 公共边）
    const southEdge = pixelToEdge(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height - 2, 3, 4)
    expect(southEdge).toEqual({ row: 1, column: 1, direction: GRID_DIR.South })

    // 点击网格中心不触发边缘命中
    expect(pixelToEdge(r1c1.x + r1c1.width / 2, r1c1.y + r1c1.height / 2, 3, 4)).toBeNull()
  })

  it('computeFitViewport 将网格居中适配容器并限制合理缩放比例', () => {
    const vp = computeFitViewport(800, 600, 4, 6)
    expect(vp.scale).toBeGreaterThan(0.25)
    expect(vp.scale).toBeLessThanOrEqual(1.6)
    expect(Number.isFinite(vp.offsetX)).toBe(true)
    expect(Number.isFinite(vp.offsetY)).toBe(true)
  })
})
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts` 写入：

```ts
import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import { createStarterLayout } from '@/utils/layoutTemplates'

describe('WarehouseCanvas 组件', () => {
  it('正常挂载并渲染图例与缩放工具栏', () => {
    const layout = createStarterLayout()
    const wrapper = mount(WarehouseCanvas, {
      props: {
        mode: 'editor',
        rows: layout.rows,
        columns: layout.columns,
        layer: 1,
        cells: layout.cells.filter((c) => c.layer === 1),
        devices: layout.devices,
        tool: 'select',
        selectedCell: null,
        selectedDeviceId: null,
        invalidCellKeys: new Set<string>(),
      },
      global: { plugins: [ElementPlus] },
    })

    expect(wrapper.text()).toContain('库位')
    expect(wrapper.text()).toContain('过道')
    expect(wrapper.text()).toContain('充电桩')
    expect(wrapper.text()).toContain('缓冲位')
    expect(wrapper.text()).toContain('井道口')
    expect(wrapper.get('[data-testid="zoom-percent"]').text()).toContain('%')
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run -- src/components/warehouse-canvas/__tests__/geometry.spec.ts src/components/warehouse-canvas/__tests__/WarehouseCanvas.spec.ts
```
Expected: FAIL（模块不存在）。

- [ ] **Step 3: 实现 `types.ts`、`geometry.ts` 与 `renderer.ts`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/types.ts` 写入：

```ts
import type { DeviceKind, GridCellKind, LayoutCellModel, LayoutDeviceModel } from '@/types/layout'
import type { DeviceRunState } from '@/types/realtime'
import type { EditorTool, SelectedCellCoord } from '@/stores/layout'

export type CanvasMode = 'editor' | 'monitor'

export interface CanvasViewport {
  scale: number
  offsetX: number
  offsetY: number
}

/** 阶段 7 监控大屏库位状态叠加信息 */
export interface CanvasLocationOverlay {
  row: number
  column: number
  status: 'Free' | 'Occupied' | 'Locked' | 'Reserved' | 'Disabled'
  containerBarcode?: string
}

/** 阶段 7 监控大屏实时设备叠加信息 */
export interface CanvasLiveDevice {
  deviceId: string
  kind: DeviceKind
  state: DeviceRunState
  row: number
  column: number
  layer: number
  batteryLevel: number | null
  isLoaded: boolean
  inHoist: boolean
  hoistId: string | null
}

/** 阶段 7 监控大屏空间预约格叠加信息 */
export interface CanvasReservationOverlay {
  row: number
  column: number
  deviceId: string
  kind: 'Physical' | 'Window'
}

export interface CanvasRenderState {
  mode: CanvasMode
  rows: number
  columns: number
  layer: number
  cells: LayoutCellModel[]
  devices: LayoutDeviceModel[]
  tool: EditorTool
  selectedCell: SelectedCellCoord | null
  selectedDeviceId: string | null
  invalidCellKeys: Set<string>
  readOnly: boolean
  fillPreviewRect: { r1: number; c1: number; r2: number; c2: number } | null
  locationOverlays?: CanvasLocationOverlay[]
  liveDevices?: CanvasLiveDevice[]
  reservations?: CanvasReservationOverlay[]
  showReservations?: boolean
}

export const CELL_KIND_META: Record<
  GridCellKind,
  { label: string; shortLabel: string; fill: string; stroke: string; textColor: string }
> = {
  Location: {
    label: '库位',
    shortLabel: '库位',
    fill: '#eff6ff',
    stroke: '#93c5fd',
    textColor: '#1d4ed8',
  },
  Aisle: {
    label: '过道',
    shortLabel: '过道',
    fill: '#f1f5f9',
    stroke: '#cbd5e1',
    textColor: '#475569',
  },
  ChargingStation: {
    label: '充电桩',
    shortLabel: '⚡桩',
    fill: '#ecfdf5',
    stroke: '#34d399',
    textColor: '#047857',
  },
  Buffer: {
    label: '缓冲位',
    shortLabel: '缓冲',
    fill: '#fffbeb',
    stroke: '#fbbf24',
    textColor: '#b45309',
  },
  HoistAccess: {
    label: '井道口',
    shortLabel: '井道',
    fill: '#f5f3ff',
    stroke: '#a78bfa',
    textColor: '#6d28d9',
  },
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/geometry.ts` 写入：

```ts
import { GRID_DIR } from '@/utils/connectivityCodec'
import type { CanvasViewport } from './types'

export const CELL_SIZE = 72
export const GRID_PADDING = 44
export const EDGE_HIT_THRESHOLD = 12
export const MIN_SCALE = 0.35
export const MAX_SCALE = 2.2

export interface GridPoint {
  row: number
  column: number
}

export interface EdgeHit {
  row: number
  column: number
  direction: number
}

export function cellRect(row: number, column: number) {
  return {
    x: GRID_PADDING + (column - 1) * CELL_SIZE,
    y: GRID_PADDING + (row - 1) * CELL_SIZE,
    width: CELL_SIZE,
    height: CELL_SIZE,
  }
}

export function gridWorldSize(rows: number, columns: number) {
  return {
    width: GRID_PADDING * 2 + columns * CELL_SIZE,
    height: GRID_PADDING * 2 + rows * CELL_SIZE,
  }
}

export function pixelToCell(
  worldX: number,
  worldY: number,
  rows: number,
  columns: number,
): GridPoint | null {
  const col = Math.floor((worldX - GRID_PADDING) / CELL_SIZE) + 1
  const row = Math.floor((worldY - GRID_PADDING) / CELL_SIZE) + 1
  if (row < 1 || row > rows || col < 1 || col > columns) {
    return null
  }
  return { row, column: col }
}

export function pixelToEdge(
  worldX: number,
  worldY: number,
  rows: number,
  columns: number,
): EdgeHit | null {
  const hit = pixelToCell(worldX, worldY, rows, columns)
  if (!hit) return null

  const rect = cellRect(hit.row, hit.column)
  const dxLeft = worldX - rect.x
  const dxRight = rect.x + rect.width - worldX
  const dyTop = worldY - rect.y
  const dyBottom = rect.y + rect.height - worldY

  const candidates: Array<{ dist: number; edge: EdgeHit }> = []
  if (dxLeft <= EDGE_HIT_THRESHOLD && hit.column > 1) {
    candidates.push({ dist: dxLeft, edge: { row: hit.row, column: hit.column - 1, direction: GRID_DIR.East } })
  }
  if (dxRight <= EDGE_HIT_THRESHOLD && hit.column < columns) {
    candidates.push({ dist: dxRight, edge: { row: hit.row, column: hit.column, direction: GRID_DIR.East } })
  }
  if (dyTop <= EDGE_HIT_THRESHOLD && hit.row > 1) {
    candidates.push({ dist: dyTop, edge: { row: hit.row - 1, column: hit.column, direction: GRID_DIR.South } })
  }
  if (dyBottom <= EDGE_HIT_THRESHOLD && hit.row < rows) {
    candidates.push({ dist: dyBottom, edge: { row: hit.row, column: hit.column, direction: GRID_DIR.South } })
  }

  if (candidates.length === 0) return null
  candidates.sort((a, b) => a.dist - b.dist)
  return candidates[0].edge
}

export function computeFitViewport(
  containerWidth: number,
  containerHeight: number,
  rows: number,
  columns: number,
): CanvasViewport {
  const safeW = Math.max(containerWidth, 200)
  const safeH = Math.max(containerHeight, 200)
  const world = gridWorldSize(rows, columns)
  const rawScale = Math.min((safeW - 24) / world.width, (safeH - 24) / world.height, 1.35)
  const scale = Math.max(MIN_SCALE, Math.min(MAX_SCALE, Number(rawScale.toFixed(2))))
  return {
    scale,
    offsetX: Math.round((safeW - world.width * scale) / 2),
    offsetY: Math.round((safeH - world.height * scale) / 2),
  }
}

export function screenToWorld(
  clientX: number,
  clientY: number,
  containerRect: { left: number; top: number },
  viewport: CanvasViewport,
): { x: number; y: number } {
  return {
    x: (clientX - containerRect.left - viewport.offsetX) / viewport.scale,
    y: (clientY - containerRect.top - viewport.offsetY) / viewport.scale,
  }
}
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/renderer.ts` 写入：

```ts
import Konva from 'konva'
import type { LayoutCellModel, LayoutDeviceModel } from '@/types/layout'
import { DIRECTION_LIST, GRID_DIR } from '@/utils/connectivityCodec'
import { cellKey } from '@/utils/layoutValidator'
import { CELL_SIZE, GRID_PADDING, cellRect, pixelToCell } from './geometry'
import { CELL_KIND_META, type CanvasRenderState, type CanvasViewport } from './types'

export interface RendererCallbacks {
  onSelectDevice: (deviceId: string) => void
  onMoveDevice: (deviceId: string, row: number, column: number) => void
}

export class WarehouseKonvaRenderer {
  private readonly stage: Konva.Stage
  private readonly gridLayer: Konva.Layer
  private readonly overlayLayer: Konva.Layer
  private readonly deviceLayer: Konva.Layer
  private readonly previewLayer: Konva.Layer
  private readonly callbacks: RendererCallbacks
  private lastState: CanvasRenderState | null = null

  constructor(container: HTMLDivElement, width: number, height: number, callbacks: RendererCallbacks) {
    this.callbacks = callbacks
    this.stage = new Konva.Stage({ container, width, height })
    this.gridLayer = new Konva.Layer()
    this.overlayLayer = new Konva.Layer()
    this.deviceLayer = new Konva.Layer()
    this.previewLayer = new Konva.Layer()
    this.stage.add(this.gridLayer, this.overlayLayer, this.deviceLayer, this.previewLayer)
  }

  resize(width: number, height: number): void {
    this.stage.width(Math.max(width, 100))
    this.stage.height(Math.max(height, 100))
  }

  setViewport(viewport: CanvasViewport): void {
    this.stage.scale({ x: viewport.scale, y: viewport.scale })
    this.stage.position({ x: viewport.offsetX, y: viewport.offsetY })
    this.stage.batchDraw()
  }

  render(state: CanvasRenderState): void {
    this.lastState = state
    this.renderGrid(state)
    this.renderOverlays(state)
    this.renderDevices(state)
    this.renderPreview(state)
  }

  private renderGrid(state: CanvasRenderState): void {
    this.gridLayer.destroyChildren()

    // 排/列坐标标尺
    for (let col = 1; col <= state.columns; col++) {
      const r = cellRect(1, col)
      this.gridLayer.add(
        new Konva.Text({
          x: r.x,
          y: GRID_PADDING - 24,
          width: CELL_SIZE,
          align: 'center',
          text: `C${String(col).padStart(2, '0')}`,
          fontSize: 12,
          fontStyle: 'bold',
          fill: '#64748b',
          listening: false,
        }),
      )
    }

    for (let row = 1; row <= state.rows; row++) {
      const r = cellRect(row, 1)
      this.gridLayer.add(
        new Konva.Text({
          x: 6,
          y: r.y + CELL_SIZE / 2 - 7,
          width: GRID_PADDING - 12,
          align: 'right',
          text: `R${row}`,
          fontSize: 12,
          fontStyle: 'bold',
          fill: '#64748b',
          listening: false,
        }),
      )
    }

    const cellMap = new Map<string, LayoutCellModel>()
    for (const c of state.cells) {
      cellMap.set(`${c.row}:${c.column}`, c)
    }

    // 绘制网格单元
    for (const cell of state.cells) {
      const rect = cellRect(cell.row, cell.column)
      const meta = CELL_KIND_META[cell.kind]
      const isSelected =
        state.selectedCell?.layer === cell.layer &&
        state.selectedCell?.row === cell.row &&
        state.selectedCell?.column === cell.column
      const isInvalid = state.invalidCellKeys.has(cellKey(cell.layer, cell.row, cell.column))

      this.gridLayer.add(
        new Konva.Rect({
          x: rect.x + 4,
          y: rect.y + 4,
          width: CELL_SIZE - 8,
          height: CELL_SIZE - 8,
          cornerRadius: 8,
          fill: meta.fill,
          stroke: isInvalid ? '#ef4444' : isSelected ? '#2563eb' : meta.stroke,
          strokeWidth: isInvalid || isSelected ? 2.5 : 1.2,
          dash: isInvalid ? [5, 3] : undefined,
          listening: false,
        }),
      )

      this.gridLayer.add(
        new Konva.Text({
          x: rect.x + 6,
          y: rect.y + 9,
          width: CELL_SIZE - 12,
          align: 'center',
          text: meta.shortLabel,
          fontSize: 11,
          fontStyle: 'bold',
          fill: meta.textColor,
          listening: false,
        }),
      )

      this.gridLayer.add(
        new Konva.Text({
          x: rect.x + 6,
          y: rect.y + CELL_SIZE - 19,
          width: CELL_SIZE - 12,
          align: 'center',
          text: `${cell.row}-${cell.column}`,
          fontSize: 10,
          fill: '#94a3b8',
          listening: false,
        }),
      )
    }

    // 绘制四向联通通道线（对称绿色通道；单向不对称或越界红色虚线预警）
    for (const cell of state.cells) {
      const rect = cellRect(cell.row, cell.column)
      const cx = rect.x + CELL_SIZE / 2
      const cy = rect.y + CELL_SIZE / 2

      for (const dir of DIRECTION_LIST) {
        if ((cell.connectivity & dir.flag) === 0) continue
        const nRow = cell.row + dir.dRow
        const nCol = cell.column + dir.dCol
        const neighbor = cellMap.get(`${nRow}:${nCol}`)
        const isSymmetric = Boolean(neighbor && (neighbor.connectivity & dir.opposite) !== 0)

        // 对称边仅由 East / South 方向绘制一次，避免重叠
        if (isSymmetric && (dir.flag === GRID_DIR.North || dir.flag === GRID_DIR.West)) {
          continue
        }

        const edgeX = cx + dir.dCol * (CELL_SIZE / 2)
        const edgeY = cy + dir.dRow * (CELL_SIZE / 2)

        if (isSymmetric) {
          this.gridLayer.add(
            new Konva.Line({
              points: [
                edgeX - dir.dCol * 11,
                edgeY - dir.dRow * 11,
                edgeX + dir.dCol * 11,
                edgeY + dir.dRow * 11,
              ],
              stroke: '#10b981',
              strokeWidth: 4,
              lineCap: 'round',
              listening: false,
            }),
          )
        } else {
          this.gridLayer.add(
            new Konva.Line({
              points: [cx + dir.dCol * 16, cy + dir.dRow * 16, edgeX, edgeY],
              stroke: '#ef4444',
              strokeWidth: 3,
              dash: [4, 3],
              listening: false,
            }),
          )
        }
      }
    }

    this.gridLayer.batchDraw()
  }

  private renderOverlays(state: CanvasRenderState): void {
    this.overlayLayer.destroyChildren()

    // 阶段 7 监控模式：库位占用色块
    if (state.locationOverlays && state.locationOverlays.length > 0) {
      const colorByStatus: Record<string, string> = {
        Occupied: 'rgba(37, 99, 235, 0.25)',
        Locked: 'rgba(245, 158, 11, 0.3)',
        Reserved: 'rgba(139, 92, 246, 0.28)',
        Disabled: 'rgba(100, 116, 139, 0.35)',
      }
      for (const ov of state.locationOverlays) {
        const color = colorByStatus[ov.status]
        if (!color) continue
        const rect = cellRect(ov.row, ov.column)
        this.overlayLayer.add(
          new Konva.Rect({
            x: rect.x + 8,
            y: rect.y + 8,
            width: CELL_SIZE - 16,
            height: CELL_SIZE - 16,
            cornerRadius: 6,
            fill: color,
            listening: false,
          }),
        )
      }
    }

    // 阶段 7 监控模式：预约路径调试开关
    if (state.showReservations && state.reservations && state.reservations.length > 0) {
      for (const res of state.reservations) {
        const rect = cellRect(res.row, res.column)
        this.overlayLayer.add(
          new Konva.Rect({
            x: rect.x + 3,
            y: rect.y + 3,
            width: CELL_SIZE - 6,
            height: CELL_SIZE - 6,
            cornerRadius: 8,
            stroke: res.kind === 'Physical' ? '#dc2626' : '#f97316',
            strokeWidth: 2,
            dash: res.kind === 'Window' ? [6, 3] : undefined,
            listening: false,
          }),
        )
      }
    }

    this.overlayLayer.batchDraw()
  }

  private renderDevices(state: CanvasRenderState): void {
    this.deviceLayer.destroyChildren()
    const canDrag = state.mode === 'editor' && !state.readOnly && state.tool === 'select'

    // 建模模式按布局设备绘制；监控模式优先叠加 liveDevices
    const list: Array<{
      deviceId: string
      kind: LayoutDeviceModel['kind']
      row: number
      column: number
      battery: number | null
      isLoaded: boolean
      inHoist: boolean
      isFault: boolean
    }> =
      state.mode === 'monitor' && state.liveDevices
        ? state.liveDevices
            .filter((d) => d.kind === 'Lift' || d.layer === state.layer)
            .map((d) => ({
              deviceId: d.deviceId,
              kind: d.kind,
              row: d.row,
              column: d.column,
              battery: d.batteryLevel,
              isLoaded: d.isLoaded,
              inHoist: d.inHoist,
              isFault: d.state === 'Fault' || d.state === 'Offline',
            }))
        : state.devices
            .filter((d) => d.kind === 'Lift' || d.layer === state.layer)
            .map((d) => ({
              deviceId: d.deviceId,
              kind: d.kind,
              row: d.row,
              column: d.column,
              battery: d.initialBattery,
              isLoaded: false,
              inHoist: false,
              isFault: false,
            }))

    // 同格多设备微偏移避免完全遮挡
    const countByCell = new Map<string, number>()

    for (const dev of list) {
      const key = `${dev.row}:${dev.column}`
      const idx = countByCell.get(key) ?? 0
      countByCell.set(key, idx + 1)

      const rect = cellRect(dev.row, dev.column)
      const cx = rect.x + CELL_SIZE / 2 + (idx % 2 === 1 ? 10 : 0)
      const cy = rect.y + CELL_SIZE / 2 + (idx > 0 ? 6 : 0)
      const isSelected = state.selectedDeviceId === dev.deviceId

      const group = new Konva.Group({
        x: cx,
        y: cy,
        draggable: canDrag,
      })

      const fill =
        dev.isFault
          ? '#dc2626'
          : dev.kind === 'Shuttle'
            ? '#0284c7'
            : dev.kind === 'Lift'
              ? '#7c3aed'
              : '#0f766e'

      if (dev.kind === 'Shuttle') {
        group.add(
          new Konva.Circle({
            radius: 17,
            fill,
            stroke: isSelected ? '#facc15' : '#ffffff',
            strokeWidth: isSelected ? 3 : 2,
          }),
        )
        if (dev.battery !== null) {
          const ratio = Math.max(0, Math.min(1, dev.battery / 100))
          group.add(
            new Konva.Arc({
              innerRadius: 19,
              outerRadius: 22,
              angle: 360 * ratio,
              rotation: -90,
              fill: dev.battery <= 20 ? '#ef4444' : '#22c55e',
              listening: false,
            }),
          )
        }
        if (dev.isLoaded) {
          group.add(
            new Konva.Rect({
              x: -6,
              y: -6,
              width: 12,
              height: 12,
              fill: '#f59e0b',
              stroke: '#ffffff',
              strokeWidth: 1,
              listening: false,
            }),
          )
        }
      } else {
        group.add(
          new Konva.Rect({
            x: -20,
            y: -13,
            width: 40,
            height: 26,
            cornerRadius: 6,
            fill,
            stroke: isSelected ? '#facc15' : '#ffffff',
            strokeWidth: isSelected ? 3 : 1.5,
          }),
        )
      }

      group.add(
        new Konva.Text({
          x: -26,
          y: -5,
          width: 52,
          align: 'center',
          text: dev.deviceId.replace('SHUTTLE-', 'S').replace('LIFT-', 'L').replace('CONVEYOR-', 'C'),
          fontSize: 10,
          fontStyle: 'bold',
          fill: '#ffffff',
          listening: false,
        }),
      )

      group.on('click tap', (evt) => {
        evt.cancelBubble = true
        this.callbacks.onSelectDevice(dev.deviceId)
      })

      if (canDrag) {
        group.on('dragend', () => {
          const current = this.lastState
          if (!current) return
          const target = pixelToCell(group.x(), group.y(), current.rows, current.columns)
          if (target) {
            this.callbacks.onMoveDevice(dev.deviceId, target.row, target.column)
          } else {
            this.renderDevices(current)
          }
        })
      }

      this.deviceLayer.add(group)
    }

    this.deviceLayer.batchDraw()
  }

  private renderPreview(state: CanvasRenderState): void {
    this.previewLayer.destroyChildren()
    const preview = state.fillPreviewRect
    if (preview) {
      const minR = Math.min(preview.r1, preview.r2)
      const maxR = Math.max(preview.r1, preview.r2)
      const minC = Math.min(preview.c1, preview.c2)
      const maxC = Math.max(preview.c1, preview.c2)
      const tl = cellRect(minR, minC)
      const br = cellRect(maxR, maxC)
      this.previewLayer.add(
        new Konva.Rect({
          x: tl.x,
          y: tl.y,
          width: br.x + CELL_SIZE - tl.x,
          height: br.y + CELL_SIZE - tl.y,
          fill: 'rgba(37, 99, 235, 0.14)',
          stroke: '#2563eb',
          strokeWidth: 2,
          dash: [6, 4],
          listening: false,
        }),
      )
    }
    this.previewLayer.batchDraw()
  }

  destroy(): void {
    this.stage.destroy()
  }
}
```

- [ ] **Step 4: 实现 `WarehouseCanvas.vue`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/warehouse-canvas/WarehouseCanvas.vue` 写入：

```vue
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { DeviceKind, GridCellKind, LayoutCellModel, LayoutDeviceModel } from '@/types/layout'
import type { EditorTool, SelectedCellCoord } from '@/stores/layout'
import { GRID_DIR } from '@/utils/connectivityCodec'
import {
  MAX_SCALE,
  MIN_SCALE,
  computeFitViewport,
  pixelToCell,
  pixelToEdge,
  screenToWorld,
} from './geometry'
import { WarehouseKonvaRenderer } from './renderer'
import {
  CELL_KIND_META,
  type CanvasLiveDevice,
  type CanvasLocationOverlay,
  type CanvasMode,
  type CanvasReservationOverlay,
  type CanvasViewport,
} from './types'

const props = withDefaults(
  defineProps<{
    mode: CanvasMode
    rows: number
    columns: number
    layer: number
    cells: LayoutCellModel[]
    devices: LayoutDeviceModel[]
    tool?: EditorTool
    selectedCell?: SelectedCellCoord | null
    selectedDeviceId?: string | null
    invalidCellKeys?: Set<string>
    readOnly?: boolean
    locationOverlays?: CanvasLocationOverlay[]
    liveDevices?: CanvasLiveDevice[]
    reservations?: CanvasReservationOverlay[]
    showReservations?: boolean
  }>(),
  {
    tool: 'select',
    selectedCell: null,
    selectedDeviceId: null,
    invalidCellKeys: () => new Set<string>(),
    readOnly: false,
    locationOverlays: undefined,
    liveDevices: undefined,
    reservations: undefined,
    showReservations: false,
  },
)

const emit = defineEmits<{
  (e: 'select-cell', coord: SelectedCellCoord | null): void
  (e: 'select-device', deviceId: string | null): void
  (e: 'paint-cell', payload: { row: number; column: number; kind: GridCellKind }): void
  (e: 'erase-cell', payload: { row: number; column: number }): void
  (e: 'batch-fill', payload: { r1: number; c1: number; r2: number; c2: number }): void
  (e: 'toggle-edge', payload: { row: number; column: number; direction: number }): void
  (e: 'move-device', payload: { deviceId: string; row: number; column: number }): void
  (e: 'drop-new-device', payload: { kind: DeviceKind; row: number; column: number }): void
}>()

const containerRef = ref<HTMLDivElement | null>(null)
const viewport = ref<CanvasViewport>({ scale: 1, offsetX: 0, offsetY: 0 })
const fillPreviewRect = ref<{ r1: number; c1: number; r2: number; c2: number } | null>(null)

let renderer: WarehouseKonvaRenderer | null = null
let resizeObserver: ResizeObserver | null = null
let isPointerDown = false
let isPanning = false
let panStart = { x: 0, y: 0, offsetX: 0, offsetY: 0 }
let lastPaintedKey = ''
let connectAnchor: { row: number; column: number } | null = null

const zoomPercent = computed(() => `${Math.round(viewport.value.scale * 100)}%`)

const legendItems = Object.entries(CELL_KIND_META).map(([key, meta]) => ({
  key,
  ...meta,
}))

function paintToolKind(tool: EditorTool): GridCellKind | null {
  switch (tool) {
    case 'paint-location':
      return 'Location'
    case 'paint-aisle':
      return 'Aisle'
    case 'paint-charging':
      return 'ChargingStation'
    case 'paint-buffer':
      return 'Buffer'
    case 'paint-hoist':
      return 'HoistAccess'
    default:
      return null
  }
}

function redraw(): void {
  if (!renderer) return
  renderer.setViewport(viewport.value)
  renderer.render({
    mode: props.mode,
    rows: props.rows,
    columns: props.columns,
    layer: props.layer,
    cells: props.cells,
    devices: props.devices,
    tool: props.tool,
    selectedCell: props.selectedCell,
    selectedDeviceId: props.selectedDeviceId,
    invalidCellKeys: props.invalidCellKeys,
    readOnly: props.readOnly,
    fillPreviewRect: fillPreviewRect.value,
    locationOverlays: props.locationOverlays,
    liveDevices: props.liveDevices,
    reservations: props.reservations,
    showReservations: props.showReservations,
  })
}

function fitToContainer(): void {
  const el = containerRef.value
  if (!el) return
  const rect = el.getBoundingClientRect()
  viewport.value = computeFitViewport(rect.width || 800, rect.height || 540, props.rows, props.columns)
  redraw()
}

function zoomBy(delta: number): void {
  const nextScale = Math.max(
    MIN_SCALE,
    Math.min(MAX_SCALE, Number((viewport.value.scale + delta).toFixed(2))),
  )
  viewport.value = { ...viewport.value, scale: nextScale }
  redraw()
}

function handleWheel(evt: WheelEvent): void {
  evt.preventDefault()
  zoomBy(evt.deltaY < 0 ? 0.1 : -0.1)
}

function worldPointFromEvent(evt: MouseEvent | DragEvent): { x: number; y: number } | null {
  const el = containerRef.value
  if (!el) return null
  return screenToWorld(evt.clientX, evt.clientY, el.getBoundingClientRect(), viewport.value)
}

function handlePointerDown(evt: MouseEvent): void {
  // 中键或按住 Alt 键平移画布
  if (evt.button === 1 || evt.altKey) {
    isPanning = true
    panStart = {
      x: evt.clientX,
      y: evt.clientY,
      offsetX: viewport.value.offsetX,
      offsetY: viewport.value.offsetY,
    }
    return
  }

  if (evt.button !== 0) return
  const pt = worldPointFromEvent(evt)
  if (!pt) return
  const cell = pixelToCell(pt.x, pt.y, props.rows, props.columns)

  if (props.mode === 'monitor' || props.readOnly) {
    emit('select-cell', cell ? { layer: props.layer, row: cell.row, column: cell.column } : null)
    return
  }

  isPointerDown = true
  lastPaintedKey = ''

  if (props.tool === 'select') {
    emit('select-cell', cell ? { layer: props.layer, row: cell.row, column: cell.column } : null)
    return
  }

  if (props.tool === 'connect') {
    const edge = pixelToEdge(pt.x, pt.y, props.rows, props.columns)
    if (edge) {
      emit('toggle-edge', edge)
      connectAnchor = null
    } else if (cell) {
      connectAnchor = cell
    }
    return
  }

  if (props.tool === 'fill-rect' && cell) {
    fillPreviewRect.value = { r1: cell.row, c1: cell.column, r2: cell.row, c2: cell.column }
    redraw()
    return
  }

  if (cell) {
    applyBrushAt(cell.row, cell.column)
  }
}

function applyBrushAt(row: number, column: number): void {
  const key = `${row}:${column}`
  if (lastPaintedKey === key) return
  lastPaintedKey = key

  if (props.tool === 'eraser') {
    emit('erase-cell', { row, column })
    return
  }
  const kind = paintToolKind(props.tool)
  if (kind) {
    emit('paint-cell', { row, column, kind })
  }
}

function handlePointerMove(evt: MouseEvent): void {
  if (isPanning) {
    viewport.value = {
      ...viewport.value,
      offsetX: panStart.offsetX + (evt.clientX - panStart.x),
      offsetY: panStart.offsetY + (evt.clientY - panStart.y),
    }
    redraw()
    return
  }

  if (!isPointerDown || props.readOnly || props.mode !== 'editor') return
  const pt = worldPointFromEvent(evt)
  if (!pt) return
  const cell = pixelToCell(pt.x, pt.y, props.rows, props.columns)
  if (!cell) return

  if (props.tool === 'fill-rect' && fillPreviewRect.value) {
    fillPreviewRect.value = { ...fillPreviewRect.value, r2: cell.row, c2: cell.column }
    redraw()
    return
  }

  if (props.tool === 'connect' && connectAnchor) {
    const dRow = cell.row - connectAnchor.row
    const dCol = cell.column - connectAnchor.column
    if (Math.abs(dRow) + Math.abs(dCol) === 1) {
      const direction =
        dRow === -1
          ? GRID_DIR.North
          : dRow === 1
            ? GRID_DIR.South
            : dCol === 1
              ? GRID_DIR.East
              : GRID_DIR.West
      emit('toggle-edge', { row: connectAnchor.row, column: connectAnchor.column, direction })
      connectAnchor = cell
    }
    return
  }

  applyBrushAt(cell.row, cell.column)
}

function handlePointerUp(): void {
  if (isPanning) {
    isPanning = false
  }
  if (props.tool === 'fill-rect' && fillPreviewRect.value) {
    emit('batch-fill', { ...fillPreviewRect.value })
    fillPreviewRect.value = null
    redraw()
  }
  isPointerDown = false
  connectAnchor = null
  lastPaintedKey = ''
}

function handleDrop(evt: DragEvent): void {
  if (props.mode !== 'editor' || props.readOnly) return
  const kind = evt.dataTransfer?.getData('application/wcs-device-kind') as DeviceKind | ''
  if (!kind) return
  const pt = worldPointFromEvent(evt)
  if (!pt) return
  const cell = pixelToCell(pt.x, pt.y, props.rows, props.columns)
  if (!cell) return
  emit('drop-new-device', { kind, row: cell.row, column: cell.column })
}

function supportsCanvas2d(): boolean {
  try {
    const testCanvas = document.createElement('canvas')
    return Boolean(testCanvas.getContext && testCanvas.getContext('2d'))
  } catch {
    return false
  }
}

onMounted(() => {
  const el = containerRef.value
  if (!el) return
  const rect = el.getBoundingClientRect()
  viewport.value = computeFitViewport(rect.width || 800, rect.height || 540, props.rows, props.columns)

  if (supportsCanvas2d()) {
    renderer = new WarehouseKonvaRenderer(el, rect.width || 800, rect.height || 540, {
      onSelectDevice: (deviceId) => emit('select-device', deviceId),
      onMoveDevice: (deviceId, row, column) => emit('move-device', { deviceId, row, column }),
    })
    redraw()
  }

  if (typeof ResizeObserver !== 'undefined') {
    resizeObserver = new ResizeObserver(() => {
      const r = el.getBoundingClientRect()
      renderer?.resize(r.width, r.height)
      redraw()
    })
    resizeObserver.observe(el)
  }
})

watch(
  () => [props.rows, props.columns],
  () => {
    fitToContainer()
  },
)

watch(
  () => [
    props.layer,
    props.cells,
    props.devices,
    props.tool,
    props.selectedCell,
    props.selectedDeviceId,
    props.invalidCellKeys,
    props.readOnly,
    props.locationOverlays,
    props.liveDevices,
    props.reservations,
    props.showReservations,
  ],
  () => redraw(),
  { deep: true },
)

onBeforeUnmount(() => {
  resizeObserver?.disconnect()
  renderer?.destroy()
  renderer = null
})
</script>

<template>
  <div class="canvas-wrapper">
    <div
      ref="containerRef"
      class="canvas-stage"
      @wheel="handleWheel"
      @mousedown="handlePointerDown"
      @mousemove="handlePointerMove"
      @mouseup="handlePointerUp"
      @mouseleave="handlePointerUp"
      @dragover.prevent
      @drop.prevent="handleDrop"
    />

    <div class="canvas-legend">
      <span v-for="item in legendItems" :key="item.key" class="legend-chip">
        <span
          class="legend-swatch"
          :style="{ backgroundColor: item.fill, borderColor: item.stroke }"
        />
        {{ item.label }}
      </span>
      <span class="legend-chip">
        <span class="legend-line ok" /> 双向联通
      </span>
      <span class="legend-chip">
        <span class="legend-line err" /> 异常联通
      </span>
    </div>

    <div class="canvas-zoom-bar">
      <el-button-group size="small">
        <el-button @click="zoomBy(-0.15)">-</el-button>
        <el-button data-testid="zoom-percent" @click="fitToContainer">{{ zoomPercent }}</el-button>
        <el-button @click="zoomBy(0.15)">+</el-button>
        <el-button @click="fitToContainer">适应</el-button>
      </el-button-group>
    </div>
  </div>
</template>

<style scoped>
.canvas-wrapper {
  position: relative;
  width: 100%;
  height: 100%;
  min-height: 420px;
  background: #f8fafc;
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  overflow: hidden;
  user-select: none;
}

.canvas-stage {
  width: 100%;
  height: 100%;
  cursor: crosshair;
}

.canvas-legend {
  position: absolute;
  top: 10px;
  left: 12px;
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
  background: rgba(255, 255, 255, 0.92);
  border: 1px solid #e2e8f0;
  border-radius: 6px;
  padding: 6px 10px;
  font-size: 12px;
  color: #334155;
  pointer-events: none;
}

.legend-chip {
  display: inline-flex;
  align-items: center;
  gap: 5px;
}

.legend-swatch {
  width: 12px;
  height: 12px;
  border-radius: 3px;
  border: 1.5px solid;
}

.legend-line {
  width: 14px;
  height: 3px;
  border-radius: 2px;
}

.legend-line.ok {
  background: #10b981;
}

.legend-line.err {
  background: #ef4444;
}

.canvas-zoom-bar {
  position: absolute;
  right: 12px;
  bottom: 12px;
}
</style>
```

- [ ] **Step 5: 运行测试与静态检查**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run; if ($LASTEXITCODE -eq 0) { npm run typecheck }; if ($LASTEXITCODE -eq 0) { npm run lint }
```
Expected: 全部测试通过、0 类型错误、0 lint 错误。

- [ ] **Step 6: 提交 Task 6**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src
git commit -m "feat(web): 实现建模与监控双模式复用的 2D Konva 仓库画布组件"
```

---
### Task 7: 仓库建模器页面与工具栏/设备箱/属性/校验/版本管理面板

**Files:**
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/DevicePalette.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/PropertyInspector.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ValidationPanel.vue`
- Create: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/VersionHistoryDrawer.vue`
- Modify: `WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/__tests__/PropertyInspector.spec.ts`
- Test: `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LayoutModelerView.spec.ts`

**Interfaces:**
- Consumes: Task 3（`useAuth`、`useRealtime`）、Task 5（`useLayoutStore`、`LayoutValidationIssue`）、Task 6（`WarehouseCanvas.vue`）
- Produces:
  - 完整的仓库 2D 建模工作台（`/warehouse/modeler`）：绘制/填充/擦除/联通编辑、多提升机与穿梭车/输送线拖放、属性微调、实时拓扑校验定位、历史版本加载与管理员发布/回滚、快捷键（`Ctrl+Z` / `Ctrl+Y` / `Delete`）及 SignalR `LayoutPublished` 更新提醒

- [ ] **Step 1: 编写失败的组件与页面集成测试（`PropertyInspector.spec.ts` 与 `LayoutModelerView.spec.ts`）**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/__tests__/PropertyInspector.spec.ts` 写入：

```ts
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
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/views/__tests__/LayoutModelerView.spec.ts` 写入：

```ts
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import LayoutModelerView from '@/views/LayoutModelerView.vue'
import { useAuthStore } from '@/stores/auth'
import { createStarterLayout } from '@/utils/layoutTemplates'
import * as layoutsApi from '@/api/layouts'

vi.mock('@/api/layouts', () => ({
  getCurrentLayoutApi: vi.fn(),
  listLayoutVersionsApi: vi.fn(),
  getLayoutVersionApi: vi.fn(),
  publishLayoutApi: vi.fn(),
  rollbackLayoutApi: vi.fn(),
}))

vi.mock('@/composables/useRealtime', () => ({
  useRealtime: () => ({
    status: { value: 'disconnected' },
    connect: vi.fn().mockResolvedValue(undefined),
    disconnect: vi.fn().mockResolvedValue(undefined),
    on: vi.fn(() => () => {}),
  }),
}))

describe('LayoutModelerView 仓库建模器页面', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    localStorage.clear()
    vi.clearAllMocks()

    const template = createStarterLayout()
    vi.mocked(layoutsApi.getCurrentLayoutApi).mockResolvedValue({
      ...template,
      warehouseId: 1,
      currentVersionNumber: 2,
      publishedAt: '2026-11-30T10:00:00Z',
    })
    vi.mocked(layoutsApi.listLayoutVersionsApi).mockResolvedValue([
      { id: 2, versionNumber: 2, publishedAt: '2026-11-30T10:00:00Z' },
    ])
  })

  it('管理员加载当前布局后允许发布并调用 publishLayoutApi', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-admin',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '1', userName: 'admin', displayName: '管理员', isActive: true, roles: ['Admin'] },
    })

    const template = createStarterLayout()
    vi.mocked(layoutsApi.publishLayoutApi).mockResolvedValue({
      ...template,
      warehouseId: 1,
      currentVersionNumber: 3,
      publishedAt: '2026-11-30T10:10:00Z',
    })

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('v2')
    const publishBtn = wrapper.get('button[data-testid="publish-layout-btn"]')
    expect(publishBtn.attributes('disabled')).toBeUndefined()
    await publishBtn.trigger('click')
    await flushPromises()

    expect(layoutsApi.publishLayoutApi).toHaveBeenCalledTimes(1)
  })

  it('非管理员（Viewer）进入建模器时展示只读提示且禁用发布按钮', async () => {
    const auth = useAuthStore()
    auth.setSession({
      token: 'jwt-viewer',
      expiresAt: new Date(Date.now() + 3600_000).toISOString(),
      user: { id: '2', userName: 'viewer', displayName: '观察员', isActive: true, roles: ['Viewer'] },
    })

    const wrapper = mount(LayoutModelerView, {
      global: { plugins: [ElementPlus] },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('只读模式')
    const publishBtn = wrapper.get('button[data-testid="publish-layout-btn"]')
    expect(publishBtn.attributes('disabled')).toBeDefined()
  })
})
```

- [ ] **Step 2: 运行测试确认失败**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run -- src/components/modeler/__tests__/PropertyInspector.spec.ts src/views/__tests__/LayoutModelerView.spec.ts
```
Expected: FAIL（组件未创建）。

- [ ] **Step 3: 实现 `ModelerToolbar.vue`、`DevicePalette.vue` 与 `PropertyInspector.vue`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ModelerToolbar.vue` 写入：

```vue
<script setup lang="ts">
import { computed } from 'vue'
import { useLayoutStore, type EditorTool } from '@/stores/layout'
import type { GridCellKind } from '@/types/layout'

const props = defineProps<{
  isAdmin: boolean
}>()

const emit = defineEmits<{
  (e: 'open-resize'): void
  (e: 'open-versions'): void
  (e: 'publish'): void
}>()

const store = useLayoutStore()

const tools: Array<{ key: EditorTool; label: string }> = [
  { key: 'select', label: '选择' },
  { key: 'paint-location', label: '库位' },
  { key: 'paint-aisle', label: '过道' },
  { key: 'paint-charging', label: '充电桩' },
  { key: 'paint-buffer', label: '缓冲位' },
  { key: 'paint-hoist', label: '井道口' },
  { key: 'fill-rect', label: '框选填充' },
  { key: 'eraser', label: '橡皮擦' },
  { key: 'connect', label: '联通线' },
]

const fillOptions: Array<{ value: GridCellKind; label: string }> = [
  { value: 'Location', label: '库位' },
  { value: 'Aisle', label: '过道' },
  { value: 'Buffer', label: '缓冲位' },
]

const layerList = computed(() =>
  Array.from({ length: store.draft.layers }, (_, i) => i + 1),
)

const publishDisabled = computed(
  () => !props.isAdmin || store.validationIssues.length > 0 || store.publishing,
)
</script>

<template>
  <div class="modeler-toolbar">
    <div class="toolbar-row">
      <div class="toolbar-group">
        <span class="group-label">工具：</span>
        <el-button-group size="small">
          <el-button
            v-for="t in tools"
            :key="t.key"
            :type="store.activeTool === t.key ? 'primary' : 'default'"
            :disabled="!isAdmin && t.key !== 'select'"
            @click="store.activeTool = t.key"
          >
            {{ t.label }}
          </el-button>
        </el-button-group>

        <el-select
          v-if="store.activeTool === 'fill-rect'"
          v-model="store.fillCellKind"
          size="small"
          style="width: 96px"
        >
          <el-option v-for="opt in fillOptions" :key="opt.value" :label="opt.label" :value="opt.value" />
        </el-select>
      </div>

      <div class="toolbar-group">
        <el-button size="small" :disabled="!isAdmin || !store.canUndo" @click="store.undo()">
          撤销
        </el-button>
        <el-button size="small" :disabled="!isAdmin || !store.canRedo" @click="store.redo()">
          重做
        </el-button>
        <el-button size="small" :disabled="!isAdmin" @click="emit('open-resize')">
          尺寸({{ store.draft.rows }}×{{ store.draft.columns }}×{{ store.draft.layers }})
        </el-button>
        <el-button size="small" :disabled="!isAdmin" @click="store.initFromTemplate()">
          重置模板
        </el-button>
        <el-button size="small" @click="emit('open-versions')">
          版本历史
          <el-tag v-if="store.currentPublishedVersion" size="small" type="success" class="ver-tag">
            v{{ store.currentPublishedVersion }}
          </el-tag>
        </el-button>
        <el-button
          type="primary"
          size="small"
          data-testid="publish-layout-btn"
          :loading="store.publishing"
          :disabled="publishDisabled"
          @click="emit('publish')"
        >
          发布布局
        </el-button>
      </div>
    </div>

    <div class="toolbar-row secondary">
      <div class="toolbar-group">
        <span class="group-label">当前楼层：</span>
        <el-radio-group v-model="store.activeLayer" size="small">
          <el-radio-button v-for="layer in layerList" :key="layer" :value="layer">
            L{{ layer }}
          </el-radio-button>
        </el-radio-group>
        <el-button
          v-if="store.draft.layers > 1"
          size="small"
          link
          type="primary"
          :disabled="!isAdmin"
          @click="store.copyLayerToOthers(store.activeLayer)"
        >
          复制 L{{ store.activeLayer }} 到其他层
        </el-button>
      </div>

      <div class="toolbar-group">
        <el-checkbox v-model="store.autoSyncSymmetry" size="small" :disabled="!isAdmin">
          联通自动双向同步
        </el-checkbox>
        <el-tag v-if="store.validationIssues.length === 0" type="success" size="small">
          拓扑校验通过
        </el-tag>
        <el-tag v-else type="danger" size="small">
          待修复问题：{{ store.validationIssues.length }}
        </el-tag>
      </div>
    </div>
  </div>
</template>

<style scoped>
.modeler-toolbar {
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 10px 12px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.toolbar-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  flex-wrap: wrap;
  gap: 8px;
}

.toolbar-row.secondary {
  padding-top: 6px;
  border-top: 1px dashed #e5e7eb;
}

.toolbar-group {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}

.group-label {
  font-size: 12px;
  color: var(--wcs-text-muted);
}

.ver-tag {
  margin-left: 6px;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/DevicePalette.vue` 写入：

```vue
<script setup lang="ts">
import { useLayoutStore } from '@/stores/layout'
import type { DeviceKind } from '@/types/layout'

defineProps<{
  readOnly: boolean
}>()

const store = useLayoutStore()

const paletteItems: Array<{ kind: DeviceKind; name: string; desc: string; color: string }> = [
  { kind: 'Shuttle', name: '四向穿梭车', desc: '端口 5101+ · 网格四向移动', color: '#0284c7' },
  { kind: 'Lift', name: '提升机', desc: '端口 5301+ · 自动生成全层井道口', color: '#7c3aed' },
  { kind: 'Conveyor', name: '输送线', desc: '端口 5201+ · 出入库站台衔接', color: '#0f766e' },
]

function onDragStart(evt: DragEvent, kind: DeviceKind): void {
  evt.dataTransfer?.setData('application/wcs-device-kind', kind)
}

function quickAdd(kind: DeviceKind): void {
  const row = store.selectedCell?.row ?? 1
  const col = store.selectedCell?.column ?? 1
  store.addDevice(kind, store.activeLayer, row, col)
}
</script>

<template>
  <div class="device-palette">
    <div class="panel-title">设备元件箱</div>
    <p class="panel-tip">拖拽到画布指定格，或点击快速添加</p>

    <div class="palette-list">
      <div
        v-for="item in paletteItems"
        :key="item.kind"
        class="palette-card"
        :class="{ disabled: readOnly }"
        :draggable="!readOnly"
        @dragstart="onDragStart($event, item.kind)"
      >
        <div class="card-head">
          <span class="kind-dot" :style="{ backgroundColor: item.color }" />
          <span class="kind-name">{{ item.name }}</span>
          <el-button
            size="small"
            link
            type="primary"
            :disabled="readOnly"
            @click="quickAdd(item.kind)"
          >
            + 添加
          </el-button>
        </div>
        <div class="kind-desc">{{ item.desc }}</div>
      </div>
    </div>

    <div class="panel-title sub">已放置设备（{{ store.draft.devices.length }}）</div>
    <el-scrollbar class="device-list-scroll">
      <div
        v-for="dev in store.draft.devices"
        :key="dev.deviceId"
        class="device-row"
        :class="{ selected: store.selectedDeviceId === dev.deviceId }"
        @click="store.selectDevice(dev.deviceId)"
      >
        <div class="dev-id">{{ dev.deviceId }}</div>
        <div class="dev-meta">
          :{{ dev.port }} · L{{ dev.layer }}-R{{ dev.row }}-C{{ dev.column }}
        </div>
      </div>
    </el-scrollbar>
  </div>
</template>

<style scoped>
.device-palette {
  width: 220px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px;
  display: flex;
  flex-direction: column;
  flex-shrink: 0;
  min-height: 0;
}

.panel-title {
  font-size: 13px;
  font-weight: 600;
  color: var(--wcs-text);
}

.panel-title.sub {
  margin-top: 14px;
  margin-bottom: 8px;
}

.panel-tip {
  margin: 4px 0 10px;
  font-size: 11px;
  color: var(--wcs-text-muted);
}

.palette-list {
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.palette-card {
  border: 1px solid #e2e8f0;
  border-radius: 6px;
  padding: 8px 10px;
  background: #f8fafc;
  cursor: grab;
}

.palette-card.disabled {
  opacity: 0.6;
  cursor: not-allowed;
}

.card-head {
  display: flex;
  align-items: center;
  gap: 6px;
}

.kind-dot {
  width: 9px;
  height: 9px;
  border-radius: 50%;
}

.kind-name {
  font-size: 12px;
  font-weight: 600;
  flex: 1;
}

.kind-desc {
  margin-top: 4px;
  font-size: 11px;
  color: #64748b;
}

.device-list-scroll {
  flex: 1;
  min-height: 120px;
}

.device-row {
  padding: 7px 8px;
  border-radius: 6px;
  cursor: pointer;
  margin-bottom: 4px;
  border: 1px solid transparent;
}

.device-row:hover {
  background: #f1f5f9;
}

.device-row.selected {
  background: #eff6ff;
  border-color: #93c5fd;
}

.dev-id {
  font-size: 12px;
  font-weight: 600;
}

.dev-meta {
  font-size: 11px;
  color: #64748b;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/PropertyInspector.vue` 写入：

```vue
<script setup lang="ts">
import { computed } from 'vue'
import { useLayoutStore } from '@/stores/layout'
import type { GridCellKind } from '@/types/layout'
import { DIRECTION_LIST, formatLocationCode } from '@/utils/connectivityCodec'

defineProps<{
  readOnly: boolean
}>()

const store = useLayoutStore()

const cellKindOptions: Array<{ value: GridCellKind; label: string }> = [
  { value: 'Location', label: '库位格' },
  { value: 'Aisle', label: '过道格' },
  { value: 'ChargingStation', label: '充电桩' },
  { value: 'Buffer', label: '缓冲位' },
  { value: 'HoistAccess', label: '井道口' },
]

const selectedStation = computed(() => {
  const c = store.selectedCellModel
  if (!c || c.kind !== 'ChargingStation') return null
  return (
    store.draft.chargingStations.find(
      (s) => s.layer === c.layer && s.row === c.row && s.column === c.column,
    ) ?? null
  )
})

const selectedBuffer = computed(() => {
  const c = store.selectedCellModel
  if (!c || c.kind !== 'Buffer') return null
  return (
    store.draft.buffers.find(
      (b) => b.layer === c.layer && b.row === c.row && b.column === c.column,
    ) ?? null
  )
})

const locationCount = computed(
  () => store.draft.cells.filter((c) => c.kind === 'Location').length,
)

function hasDirection(flag: number): boolean {
  const c = store.selectedCellModel
  return Boolean(c && (c.connectivity & flag) !== 0)
}

function toggleDir(flag: number): void {
  const c = store.selectedCellModel
  if (!c) return
  const next = hasDirection(flag) ? c.connectivity & ~flag : c.connectivity | flag
  store.setCellConnectivity(c.layer, c.row, c.column, next)
}
</script>

<template>
  <div class="property-inspector">
    <!-- 网格属性 -->
    <template v-if="store.selectedCellModel">
      <div class="panel-title">网格单元属性</div>
      <div class="coord-badge">
        L{{ store.selectedCellModel.layer }} · R{{ store.selectedCellModel.row }} · C{{ store.selectedCellModel.column }}
        <span v-if="store.selectedCellModel.kind === 'Location'" class="loc-code">
          ({{ formatLocationCode(store.selectedCellModel.row, store.selectedCellModel.column, store.selectedCellModel.layer) }})
        </span>
      </div>

      <el-form label-position="top" size="small">
        <el-form-item label="网格类型">
          <el-select
            :model-value="store.selectedCellModel.kind"
            :disabled="readOnly"
            style="width: 100%"
            @update:model-value="
              (val: GridCellKind) =>
                store.paintCell(
                  store.selectedCellModel!.layer,
                  store.selectedCellModel!.row,
                  store.selectedCellModel!.column,
                  val,
                )
            "
          >
            <el-option v-for="opt in cellKindOptions" :key="opt.value" :label="opt.label" :value="opt.value" />
          </el-select>
        </el-form-item>

        <el-form-item label="四向联通关系">
          <div class="dir-grid">
            <el-checkbox
              v-for="dir in DIRECTION_LIST"
              :key="dir.name"
              :model-value="hasDirection(dir.flag)"
              :disabled="readOnly"
              @change="toggleDir(dir.flag)"
            >
              {{ dir.label }}
            </el-checkbox>
          </div>
        </el-form-item>

        <el-form-item v-if="selectedStation" label="充电桩编号">
          <el-input
            :model-value="selectedStation.code"
            :disabled="readOnly"
            maxlength="32"
            @change="
              (val: string | number) =>
                store.updateStationMeta(
                  selectedStation!.layer,
                  selectedStation!.row,
                  selectedStation!.column,
                  String(val),
                )
            "
          />
        </el-form-item>

        <template v-if="selectedBuffer">
          <el-form-item label="缓冲位编号">
            <el-input
              :model-value="selectedBuffer.code"
              :disabled="readOnly"
              maxlength="32"
              @change="
                (val: string | number) =>
                  store.updateBufferMeta(
                    selectedBuffer!.layer,
                    selectedBuffer!.row,
                    selectedBuffer!.column,
                    { code: String(val) },
                  )
              "
            />
          </el-form-item>
          <el-form-item label="缓冲位容量">
            <el-input-number
              :model-value="selectedBuffer.capacity"
              :disabled="readOnly"
              :min="1"
              :max="10"
              style="width: 100%"
              @change="
                (val: number | undefined) =>
                  val &&
                  store.updateBufferMeta(
                    selectedBuffer!.layer,
                    selectedBuffer!.row,
                    selectedBuffer!.column,
                    { capacity: val },
                  )
              "
            />
          </el-form-item>
        </template>
      </el-form>
    </template>

    <!-- 设备属性 -->
    <template v-else-if="store.selectedDeviceModel">
      <div class="panel-title">设备属性</div>
      <el-tag size="small" class="kind-tag">{{ store.selectedDeviceModel.kind }}</el-tag>

      <el-form label-position="top" size="small">
        <el-form-item label="设备编号">
          <el-input
            :model-value="store.selectedDeviceModel.deviceId"
            :disabled="readOnly"
            maxlength="32"
            @change="
              (val: string | number) =>
                store.updateDevice(store.selectedDeviceModel!.deviceId, { deviceId: String(val) })
            "
          />
        </el-form-item>

        <el-form-item label="TCP 端口">
          <el-input-number
            :model-value="store.selectedDeviceModel.port"
            :disabled="readOnly"
            :min="1"
            :max="65535"
            style="width: 100%"
            @change="
              (val: number | undefined) =>
                val && store.updateDevice(store.selectedDeviceModel!.deviceId, { port: val })
            "
          />
        </el-form-item>

        <div class="coord-inputs">
          <el-form-item label="排 (Row)">
            <el-input-number
              :model-value="store.selectedDeviceModel.row"
              :disabled="readOnly"
              :min="1"
              :max="store.draft.rows"
              controls-position="right"
              style="width: 100%"
              @change="
                (val: number | undefined) =>
                  val && store.updateDevice(store.selectedDeviceModel!.deviceId, { row: val })
              "
            />
          </el-form-item>
          <el-form-item label="列 (Col)">
            <el-input-number
              :model-value="store.selectedDeviceModel.column"
              :disabled="readOnly"
              :min="1"
              :max="store.draft.columns"
              controls-position="right"
              style="width: 100%"
              @change="
                (val: number | undefined) =>
                  val && store.updateDevice(store.selectedDeviceModel!.deviceId, { column: val })
              "
            />
          </el-form-item>
        </div>

        <el-form-item v-if="store.selectedDeviceModel.kind !== 'Lift'" label="初始楼层">
          <el-input-number
            :model-value="store.selectedDeviceModel.layer"
            :disabled="readOnly"
            :min="1"
            :max="store.draft.layers"
            style="width: 100%"
            @change="
              (val: number | undefined) =>
                val && store.updateDevice(store.selectedDeviceModel!.deviceId, { layer: val })
            "
          />
        </el-form-item>

        <el-form-item v-if="store.selectedDeviceModel.kind === 'Shuttle'" label="初始电量 (%)">
          <el-slider
            :model-value="store.selectedDeviceModel.initialBattery ?? 100"
            :disabled="readOnly"
            :min="0"
            :max="100"
            show-input
            @change="
              (val: number | number[]) =>
                typeof val === 'number' &&
                store.updateDevice(store.selectedDeviceModel!.deviceId, { initialBattery: val })
            "
          />
        </el-form-item>

        <el-button
          type="danger"
          plain
          size="small"
          style="width: 100%"
          :disabled="readOnly"
          @click="store.removeDevice(store.selectedDeviceModel.deviceId)"
        >
          删除设备
        </el-button>
      </el-form>
    </template>

    <!-- 仓库概览 -->
    <template v-else>
      <div class="panel-title">仓库基础配置</div>
      <el-form label-position="top" size="small" style="margin-top: 10px">
        <el-form-item label="仓库名称">
          <el-input
            :model-value="store.draft.warehouseName"
            :disabled="readOnly"
            maxlength="64"
            @change="(val: string | number) => store.setWarehouseName(String(val))"
          />
        </el-form-item>
      </el-form>

      <el-descriptions :column="1" size="small" border>
        <el-descriptions-item label="仓库尺寸">
          {{ store.draft.rows }} 排 × {{ store.draft.columns }} 列 × {{ store.draft.layers }} 层
        </el-descriptions-item>
        <el-descriptions-item label="生成库位数">{{ locationCount }} 个</el-descriptions-item>
        <el-descriptions-item label="充电桩数">{{ store.draft.chargingStations.length }} 个</el-descriptions-item>
        <el-descriptions-item label="缓冲位数">{{ store.draft.buffers.length }} 个</el-descriptions-item>
        <el-descriptions-item label="设备总数">{{ store.draft.devices.length }} 台</el-descriptions-item>
      </el-descriptions>
    </template>
  </div>
</template>

<style scoped>
.property-inspector {
  width: 268px;
  background: var(--wcs-surface);
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px;
  flex-shrink: 0;
  overflow-y: auto;
}

.panel-title {
  font-size: 13px;
  font-weight: 600;
  margin-bottom: 8px;
}

.coord-badge {
  font-size: 12px;
  background: #f1f5f9;
  color: #334155;
  padding: 6px 8px;
  border-radius: 6px;
  margin-bottom: 12px;
}

.loc-code {
  color: #1d4ed8;
  font-weight: 600;
}

.dir-grid {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 6px;
}

.kind-tag {
  margin-bottom: 10px;
}

.coord-inputs {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: 8px;
}
</style>
```
- [ ] **Step 4: 实现 `ValidationPanel.vue`、`VersionHistoryDrawer.vue` 与完整的 `LayoutModelerView.vue`**

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/ValidationPanel.vue` 写入：

```vue
<script setup lang="ts">
import type { LayoutValidationIssue } from '@/utils/layoutValidator'

defineProps<{
  issues: LayoutValidationIssue[]
}>()

const emit = defineEmits<{
  (e: 'focus-issue', issue: LayoutValidationIssue): void
}>()
</script>

<template>
  <div class="validation-panel" :class="{ clean: issues.length === 0 }">
    <div class="panel-header">
      <span class="title">
        实时拓扑与设备校验
        <el-tag :type="issues.length === 0 ? 'success' : 'danger'" size="small">
          {{ issues.length === 0 ? '全部通过' : `${issues.length} 项错误` }}
        </el-tag>
      </span>
      <span v-if="issues.length > 0" class="hint">点击任意错误项可自动跳转定位</span>
    </div>

    <div v-if="issues.length > 0" class="issue-list">
      <button
        v-for="(issue, idx) in issues"
        :key="`${issue.code}-${idx}`"
        type="button"
        class="issue-item"
        @click="emit('focus-issue', issue)"
      >
        <span class="issue-code">{{ issue.code }}</span>
        <span class="issue-msg">{{ issue.message }}</span>
      </button>
    </div>
  </div>
</template>

<style scoped>
.validation-panel {
  background: var(--wcs-surface);
  border: 1px solid #fecaca;
  border-radius: 8px;
  padding: 8px 12px;
}

.validation-panel.clean {
  border-color: #bbf7d0;
}

.panel-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}

.title {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  font-size: 12px;
  font-weight: 600;
}

.hint {
  font-size: 11px;
  color: var(--wcs-text-muted);
}

.issue-list {
  margin-top: 8px;
  max-height: 112px;
  overflow-y: auto;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.issue-item {
  border: none;
  background: #fef2f2;
  color: #991b1b;
  border-radius: 4px;
  padding: 5px 8px;
  text-align: left;
  cursor: pointer;
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 12px;
}

.issue-item:hover {
  background: #fee2e2;
}

.issue-code {
  font-family: monospace;
  font-size: 11px;
  background: rgba(153, 27, 27, 0.12);
  padding: 1px 5px;
  border-radius: 3px;
  flex-shrink: 0;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/components/modeler/VersionHistoryDrawer.vue` 写入：

```vue
<script setup lang="ts">
import type { LayoutVersionSummary } from '@/types/layout'

defineProps<{
  modelValue: boolean
  versions: LayoutVersionSummary[]
  currentVersion: number | null
  isAdmin: boolean
  loading: boolean
}>()

const emit = defineEmits<{
  (e: 'update:modelValue', visible: boolean): void
  (e: 'load-version', versionNumber: number): void
  (e: 'rollback-version', versionNumber: number): void
}>()

function formatTime(iso: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return iso
  const y = date.getFullYear()
  const m = String(date.getMonth() + 1).padStart(2, '0')
  const d = String(date.getDate()).padStart(2, '0')
  const hh = String(date.getHours()).padStart(2, '0')
  const mm = String(date.getMinutes()).padStart(2, '0')
  const ss = String(date.getSeconds()).padStart(2, '0')
  return `${y}年${m}月${d}日 ${hh}:${mm}:${ss}`
}
</script>

<template>
  <el-drawer
    :model-value="modelValue"
    title="布局版本历史与回滚"
    size="420px"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <el-empty v-if="versions.length === 0" description="暂无已发布布局版本" />

    <div v-else class="version-list">
      <div v-for="ver in versions" :key="ver.id" class="version-card">
        <div class="ver-head">
          <span class="ver-no">版本 v{{ ver.versionNumber }}</span>
          <el-tag v-if="ver.versionNumber === currentVersion" type="success" size="small">
            当前生效
          </el-tag>
        </div>
        <div class="ver-time">发布时间：{{ formatTime(ver.publishedAt) }}</div>
        <div class="ver-actions">
          <el-button size="small" :loading="loading" @click="emit('load-version', ver.versionNumber)">
            载入画布预览
          </el-button>
          <el-popconfirm
            v-if="isAdmin && ver.versionNumber !== currentVersion"
            :title="`确认回滚生效布局至版本 v${ver.versionNumber}？（空仓状态才允许回滚）`"
            confirm-button-text="确认回滚"
            cancel-button-text="取消"
            @confirm="emit('rollback-version', ver.versionNumber)"
          >
            <template #reference>
              <el-button size="small" type="warning" plain :loading="loading">
                回滚至此版本
              </el-button>
            </template>
          </el-popconfirm>
        </div>
      </div>
    </div>
  </el-drawer>
</template>

<style scoped>
.version-list {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.version-card {
  border: 1px solid var(--wcs-border);
  border-radius: 8px;
  padding: 12px;
  background: #f8fafc;
}

.ver-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 6px;
}

.ver-no {
  font-weight: 600;
  font-size: 14px;
}

.ver-time {
  font-size: 12px;
  color: var(--wcs-text-muted);
  margin-bottom: 10px;
}

.ver-actions {
  display: flex;
  gap: 8px;
}
</style>
```

在 `WcsDemoSolution/src/WcsDemo.Web/src/views/LayoutModelerView.vue` 写入：

```vue
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { ElMessage } from 'element-plus'
import { useAuthStore } from '@/stores/auth'
import { useRealtime } from '@/composables/useRealtime'
import { useLayoutStore } from '@/stores/layout'
import type { LayoutValidationIssue } from '@/utils/layoutValidator'
import WarehouseCanvas from '@/components/warehouse-canvas/WarehouseCanvas.vue'
import ModelerToolbar from '@/components/modeler/ModelerToolbar.vue'
import DevicePalette from '@/components/modeler/DevicePalette.vue'
import PropertyInspector from '@/components/modeler/PropertyInspector.vue'
import ValidationPanel from '@/components/modeler/ValidationPanel.vue'
import VersionHistoryDrawer from '@/components/modeler/VersionHistoryDrawer.vue'

const authStore = useAuthStore()
const realtime = useRealtime()
const store = useLayoutStore()

const isAdmin = computed(() => authStore.isAdmin)
const readOnly = computed(() => !isAdmin.value)
const versionsDrawerVisible = ref(false)
const resizeDialogVisible = ref(false)
const resizeForm = reactive({ rows: 3, columns: 4, layers: 2 })
const externalUpdateNotice = ref<string | null>(null)

let unsubscribeLayoutEvent: (() => void) | null = null

function openResizeDialog(): void {
  resizeForm.rows = store.draft.rows
  resizeForm.columns = store.draft.columns
  resizeForm.layers = store.draft.layers
  resizeDialogVisible.value = true
}

function confirmResize(): void {
  store.resizeWarehouse(resizeForm.rows, resizeForm.columns, resizeForm.layers)
  resizeDialogVisible.value = false
  ElMessage.success(`仓库尺寸已调整为 ${resizeForm.rows}×${resizeForm.columns}×${resizeForm.layers}`)
}

async function handlePublish(): Promise<void> {
  if (store.validationIssues.length > 0) {
    ElMessage.warning('请先修复全部拓扑或设备校验错误后再发布')
    return
  }
  try {
    await store.publishCurrentDraft()
    externalUpdateNotice.value = null
    ElMessage.success(`布局版本 v${store.currentPublishedVersion} 发布成功，WCS 与模拟器将热重载`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '布局发布失败')
  }
}

async function handleLoadVersion(versionNumber: number): Promise<void> {
  try {
    await store.loadVersion(versionNumber)
    versionsDrawerVisible.value = false
    ElMessage.info(`已将历史版本 v${versionNumber} 载入画布草稿`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载历史版本失败')
  }
}

async function handleRollback(versionNumber: number): Promise<void> {
  try {
    await store.rollbackToVersion(versionNumber)
    versionsDrawerVisible.value = false
    externalUpdateNotice.value = null
    ElMessage.success(`已回滚至版本 v${versionNumber}`)
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '布局回滚失败')
  }
}

function handleFocusIssue(issue: LayoutValidationIssue): void {
  if (issue.layer) {
    store.activeLayer = issue.layer
  }
  if (issue.deviceId) {
    store.selectDevice(issue.deviceId)
  } else if (issue.layer && issue.row && issue.column) {
    store.selectCell({ layer: issue.layer, row: issue.row, column: issue.column })
  }
}

function handleKeydown(evt: KeyboardEvent): void {
  if (readOnly.value) return
  const target = evt.target as HTMLElement | null
  if (target && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName)) return

  if ((evt.ctrlKey || evt.metaKey) && evt.key.toLowerCase() === 'z') {
    evt.preventDefault()
    if (evt.shiftKey) {
      store.redo()
    } else {
      store.undo()
    }
  } else if ((evt.ctrlKey || evt.metaKey) && evt.key.toLowerCase() === 'y') {
    evt.preventDefault()
    store.redo()
  } else if (evt.key === 'Delete' && store.selectedDeviceId) {
    evt.preventDefault()
    store.removeDevice(store.selectedDeviceId)
  }
}

onMounted(async () => {
  window.addEventListener('keydown', handleKeydown)
  try {
    await store.loadCurrentLayout()
  } catch (err) {
    ElMessage.error(err instanceof Error ? err.message : '加载当前仓库布局失败')
  }

  unsubscribeLayoutEvent = realtime.on('LayoutPublished', (ev) => {
    if (store.currentPublishedVersion !== ev.versionNumber) {
      externalUpdateNotice.value = `检测到服务器已发布新布局版本 v${ev.versionNumber}，点击刷新以同步最新布局。`
    }
  })
  realtime.connect().catch(() => {
    // 建模器离线编辑不因 SignalR 未连接阻塞
  })
})

onBeforeUnmount(() => {
  window.removeEventListener('keydown', handleKeydown)
  unsubscribeLayoutEvent?.()
})
</script>

<template>
  <div v-loading="store.loading" class="modeler-page">
    <el-alert
      v-if="readOnly"
      title="当前账号为只读模式（仅 Admin 角色允许编辑、发布与回滚仓库布局）"
      type="info"
      show-icon
      :closable="false"
    />

    <el-alert
      v-if="store.isEmptyServerLayout"
      title="仓库尚未发布任何布局版本：已自动载入标准演示模板（3×4×2，含双提升机与充电桩），微调后点击「发布布局」即可生效。"
      type="warning"
      show-icon
      :closable="false"
    />

    <el-alert
      v-if="externalUpdateNotice"
      :title="externalUpdateNotice"
      type="success"
      show-icon
      @close="externalUpdateNotice = null"
    >
      <template #default>
        <el-button size="small" type="primary" link @click="store.loadCurrentLayout()">
          立即刷新布局
        </el-button>
      </template>
    </el-alert>

    <ModelerToolbar
      :is-admin="isAdmin"
      @open-resize="openResizeDialog"
      @open-versions="versionsDrawerVisible = true"
      @publish="handlePublish"
    />

    <div class="modeler-workspace">
      <DevicePalette :read-only="readOnly" />

      <div class="canvas-pane">
        <WarehouseCanvas
          mode="editor"
          :rows="store.draft.rows"
          :columns="store.draft.columns"
          :layer="store.activeLayer"
          :cells="store.activeLayerCells"
          :devices="store.activeLayerDevices"
          :tool="store.activeTool"
          :selected-cell="store.selectedCell"
          :selected-device-id="store.selectedDeviceId"
          :invalid-cell-keys="store.invalidCellKeys"
          :read-only="readOnly"
          @select-cell="store.selectCell"
          @select-device="store.selectDevice"
          @paint-cell="(p) => store.paintCell(store.activeLayer, p.row, p.column, p.kind)"
          @erase-cell="(p) => store.eraseCell(store.activeLayer, p.row, p.column)"
          @batch-fill="
            (r) => store.batchFillRect(store.activeLayer, r.r1, r.c1, r.r2, r.c2, store.fillCellKind)
          "
          @toggle-edge="
            (e) => store.toggleEdgeConnectivity(store.activeLayer, e.row, e.column, e.direction)
          "
          @move-device="(m) => store.moveDevice(m.deviceId, store.activeLayer, m.row, m.column)"
          @drop-new-device="(d) => store.addDevice(d.kind, store.activeLayer, d.row, d.column)"
        />
      </div>

      <PropertyInspector :read-only="readOnly" />
    </div>

    <ValidationPanel :issues="store.validationIssues" @focus-issue="handleFocusIssue" />

    <VersionHistoryDrawer
      v-model="versionsDrawerVisible"
      :versions="store.versions"
      :current-version="store.currentPublishedVersion"
      :is-admin="isAdmin"
      :loading="store.loading || store.publishing"
      @load-version="handleLoadVersion"
      @rollback-version="handleRollback"
    />

    <el-dialog v-model="resizeDialogVisible" title="调整仓库尺寸" width="380px">
      <el-form label-width="96px" size="default">
        <el-form-item label="排数 (Rows)">
          <el-input-number v-model="resizeForm.rows" :min="2" :max="20" />
        </el-form-item>
        <el-form-item label="列数 (Columns)">
          <el-input-number v-model="resizeForm.columns" :min="3" :max="30" />
        </el-form-item>
        <el-form-item label="层数 (Layers)">
          <el-input-number v-model="resizeForm.layers" :min="1" :max="12" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button @click="resizeDialogVisible = false">取消</el-button>
        <el-button type="primary" @click="confirmResize">应用尺寸</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
.modeler-page {
  height: 100%;
  padding: 12px;
  display: flex;
  flex-direction: column;
  gap: 10px;
  min-height: 0;
}

.modeler-workspace {
  flex: 1;
  display: flex;
  gap: 10px;
  min-height: 440px;
}

.canvas-pane {
  flex: 1;
  min-width: 0;
  min-height: 440px;
}
</style>
```

- [ ] **Step 5: 运行全部前端测试、类型检查、Lint 与生产构建**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run test:run; if ($LASTEXITCODE -eq 0) { npm run typecheck }; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: 全部测试套件 PASS、0 TypeScript 错误、0 ESLint 错误、`vite build` 成功输出 `dist/`。

- [ ] **Step 6: 提交 Task 7**

```powershell
git add WcsDemoSolution/src/WcsDemo.Web/src
git commit -m "feat(web): 实现仓库 2D 建模器页面及工具栏、设备箱、属性、校验与版本面板"
```

---

### Task 8: 阶段 6 全量验证与前后端回归校验

**Files:**
- Check only（无新增业务文件；确认工作区整洁、全量构建与测试绿灯）

**Interfaces:**
- Consumes: Task 1–7 全部前端代码与测试、既有 `.NET` 后端解决方案

- [ ] **Step 1: 前端全量门禁校验（类型 + Lint + 全量 Vitest + 生产构建）**

Run:
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution\src\WcsDemo.Web
npm run typecheck; if ($LASTEXITCODE -eq 0) { npm run lint }; if ($LASTEXITCODE -eq 0) { npm run test:run }; if ($LASTEXITCODE -eq 0) { npm run build }
```
Expected: 全部 0 错误、0 失败；确认 `git status` 未追踪 `node_modules/` 与 `dist/`。

- [ ] **Step 2: 后端零回归校验（确认后端 443 个测试依旧全绿）**

Run（按 Windows 沙箱规范，先沙箱构建再在沙箱外执行测试）：
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution
dotnet build WcsDemoSolution.slnx -p:UseSharedCompilation=false -m:1
```
随后使用 `BypassSandbox: true` 执行：
```powershell
Set-Location d:\.net\WCSDemo\WcsDemoSolution
dotnet test WcsDemoSolution.slnx --no-build
```
Expected: `WcsDemoSolution.slnx` 构建 0 警告 0 错误，443 个后端测试全部通过。

- [ ] **Step 3: 人工/联调核对清单（可选本地实机验证）**

确认本地同时启动 `WcsDemoWebApi`（`http://localhost:5294`）与 `npm run dev`（`http://localhost:5173`）后：
1. 未登录访问 `/warehouse/modeler` 自动跳转 `/login?redirect=/warehouse/modeler`
2. 使用 `admin` / `Admin@123` 登录成功进入建模器
3. 空仓首次打开自动载入标准 3×4×2 演示模板，校验通过
4. 绘制库位/过道/充电桩/缓冲位、使用联通线工具切换双向联通、拖入新提升机验证全层井道口自动同步、在属性面板调整端口与初始电量
5. 点击「发布布局」返回 200，版本徽标更新为 `v1`，版本历史抽屉可查看并加载/回滚

- [ ] **Step 4: 收尾同步（合并至 `main` 后执行）**

按 `.agents/rules/phase-workflow.md` 规范，整分支终审通过并合并至 `main` 后，同步更新 `WcsDemoSolution/docs/progress.md` 与 `CLAUDE.md`。
