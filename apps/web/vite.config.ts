import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'
import { readFileSync, readdirSync } from 'node:fs'
import { resolve } from 'node:path'

// Only immutable PDF renderer resources are served here, never document data.
function labPdfAssets(): import('vite').Plugin {
  const root = resolve(import.meta.dirname, 'node_modules/pdfjs-dist')
  const files = new Map<string, { source: Buffer; mime: string }>()
  for (const folder of ['standard_fonts', 'cmaps', 'wasm'])
    for (const name of readdirSync(resolve(root, folder))) {
      if (!/^[a-zA-Z0-9_.-]+$/.test(name)) continue
      files.set(`lab-pdf-assets/${folder}/${name}`, { source: readFileSync(resolve(root, folder, name)), mime: name.endsWith('.wasm') ? 'application/wasm' : 'application/octet-stream' })
    }
  files.set('lab-pdf-assets/LICENSE.txt', { source: readFileSync(resolve(root, 'LICENSE')), mime: 'text/plain; charset=utf-8' })
  return {
    name: 'lab-pdf-local-assets',
    configureServer(server: import('vite').ViteDevServer) {
      server.middlewares.use((request, response, next) => {
        const asset = files.get(request.url?.split('?')[0]?.slice(1) ?? '')
        if (!asset) return next()
        response.setHeader('Content-Type', asset.mime); response.setHeader('X-Content-Type-Options', 'nosniff'); response.end(asset.source)
      })
    },
    generateBundle() { for (const [fileName, file] of files) this.emitFile({ type: 'asset', fileName, source: file.source }) },
  }
}

const certificate = process.env.SMART_NUTRITION_HTTPS_CERT
const key = process.env.SMART_NUTRITION_HTTPS_KEY
if (Boolean(certificate) !== Boolean(key)) throw new Error('Both development HTTPS certificate paths are required.')
// Anonymous auth also stays on HTTPS when the API HTTPS profile redirects HTTP.
const anonymousAuthTarget = certificate ? 'https://localhost:7099' : 'http://127.0.0.1:5052'

// https://vite.dev/config/
export default defineConfig({
  define: { __LAB_ANALYTE_CATALOG__: readFileSync(resolve(import.meta.dirname, '../../backend/src/SmartNutrition.Api/Features/LabReports/lab-analytes.json'), 'utf8') },
  plugins: [react(), labPdfAssets()],
  server: {
    host: certificate ? 'localhost' : '127.0.0.1', strictPort: true,
    ...(certificate && key ? { https: { cert: readFileSync(certificate), key: readFileSync(key) } } : {}),
    proxy: {
      '/api/v1/auth/register': { target: anonymousAuthTarget, secure: true },
      '/api/v1/auth/verify-email': { target: anonymousAuthTarget, secure: true },
      '/api/v1/auth/resend-verification': { target: anonymousAuthTarget, secure: true },
      '/api/v1/auth/password-reset-requests': { target: anonymousAuthTarget, secure: true },
      '/api/v1/auth/reset-password': { target: anonymousAuthTarget, secure: true },
      '/api/v1/auth/csrf': { target: 'https://localhost:7099', secure: true },
      '/api/v1/auth/web-session': { target: 'https://localhost:7099', secure: true },
      '/api/v1/auth/me': { target: 'https://localhost:7099', secure: true },
      '/api/v1/auth/admin-web-session': { target: 'https://localhost:7099', secure: true },
      '/api/v1/auth/admin-email-code': { target: 'https://localhost:7099', secure: true },
      '/api/v1/dietitians/apply': { target: anonymousAuthTarget, secure: true },
      '/api/v1/dietitians': { target: 'https://localhost:7099', secure: true },
      '/api/v1/admin/dietitians': { target: 'https://localhost:7099', secure: true },
      '/api/v1/dietitian-relationships': { target: 'https://localhost:7099', secure: true },
      '/api/v1/data-sharing-permissions': { target: 'https://localhost:7099', secure: true },
      '/api/v1/lab-reports': { target: 'https://localhost:7099', secure: true },
      '/api/v1/consent-records': { target: 'https://localhost:7099', secure: true },
      '/api/v1/dietitian/clients': { target: 'https://localhost:7099', secure: true },
      '/api/v1/meal-logs': { target: 'https://localhost:7099', secure: true },
      '/api/v1/nutrition-plans': { target: 'https://localhost:7099', secure: true },
      '/api/v1/client-tasks': { target: 'https://localhost:7099', secure: true },
      '/api/v1/dietitian/overview': { target: 'https://localhost:7099', secure: true },
      '/api/v1/dietitian/meal-review-queue': { target: 'https://localhost:7099', secure: true },
      '/api/v1/food-items': { target: 'https://localhost:7099', secure: true },
      '/api/v1/nutrition-plan-templates': { target: 'https://localhost:7099', secure: true },
    },
  },
  preview: { host: '127.0.0.1', strictPort: true },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    restoreMocks: true,
  },
})
