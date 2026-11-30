import { expect, test } from '@playwright/test'
import type { Page } from '@playwright/test'
import { labClientId, labExpertId, labJob, labJobId, labReport, labResult, labTime, labVersion, labVersionId, syntheticLabPdf } from '../src/features/labReports/labReportFixtures.js'

async function fixtures(page: Page, image?: Buffer) {
  let version = 1, knownJob = false, denied = false, posts = 0
  const document = image ?? Buffer.from(syntheticLabPdf(true)), mediaType = image ? 'image/png' : 'application/pdf'
  const requests: string[] = [], external: string[] = [], errors: string[] = []
  const origin = new URL(test.info().project.use.baseURL!).origin
  page.on('pageerror', error => errors.push(error.message))
  page.on('request', request => { const url = request.url(); if (/^https?:/.test(url) && new URL(url).origin !== origin) external.push(url) })
  await page.route('**/api/**', async route => {
    const request = route.request(), url = new URL(request.url()), path = url.pathname
    requests.push(`${request.method()} ${path}${url.search}`)
    const json = (value: unknown, status = 200) => route.fulfill({ status, json: value, headers: { 'Cache-Control': 'no-store' } })
    if (path.endsWith('/auth/csrf')) return json({ requestToken: 'synthetic-lab-csrf' })
    if (path.endsWith('/auth/me')) return json({ id: '99999999-9999-4999-8999-999999999999', displayName: 'Sentetik Diyetisyen', email: 'lab@example.test', role: 'dietitian', isEmailVerified: true })
    if (path.endsWith('/dietitians/me')) return json({ id: labExpertId, displayName: 'Sentetik Diyetisyen', isVerified: true })
    if (path.endsWith('/dashboard')) return json({ clientId: labClientId, displayName: 'Sentetik Danışan' })
    if (path.includes('lab-reports')) {
      expect(request.headers()['x-profile-context']).toBe('dietitian')
      if (denied) return json({ error: { code: 'forbidden', message: 'Synthetic denial' }, requestId: 'synthetic' }, 403)
      const report = labReport({ versionNumber: version, processingStatus: knownJob ? version > 1 ? 'succeeded' : 'queued' : null })
      report.document!.sizeBytes = document.byteLength
      report.document!.mediaType = mediaType
      report.document!.originalFileName = image ? 'sentetik-tahlil.png' : 'sentetik-tahlil.pdf'
      if (path.includes('/clients/')) return json({ items: [report], totalCount: 1 })
      if (path.endsWith('/document')) return route.fulfill({ contentType: mediaType, body: document, headers: { 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff', 'Content-Disposition': 'attachment' } })
      if (path.endsWith('/results')) { expect(url.searchParams.get('versionNumber')).toBe(String(version)); return json({ items: [labResult()], totalCount: 1 }) }
      if (path.endsWith('/versions')) { const { snapshot: _s, reason: _r, ...info } = labVersion(); return json({ items: [info], totalCount: 1 }) }
      if (path.endsWith(`/versions/${labVersionId}`)) return json(labVersion())
      if (path.endsWith('/analyses') && request.method() === 'POST') {
        expect(request.headers()['x-csrf-token']).toBe('synthetic-lab-csrf'); expect(request.postDataJSON()).toEqual({ expectedVersionNumber: version })
        posts++; knownJob = true; return json(labJob(), 202)
      }
      if (path.endsWith(`/analyses/${labJobId}`)) return json(labJob(version > 1 ? { status: 'succeeded', startedAt: labTime, completedAt: labTime } : {}))
      return json(report)
    }
    return json({ error: { code: 'forbidden', message: 'Synthetic endpoint not enabled' }, requestId: 'synthetic' }, 403)
  })
  return { requests, external, errors, posts: () => posts, finish: () => { version = 2 }, deny: () => { denied = true } }
}
async function open(page: Page) {
  await page.goto(`/calisma-alani/danisanlar/${labClientId}?bolum=tahliller`)
  await page.getByRole('button', { name: /Sentetik Laboratuvar.*sentetik-tahlil/ }).click()
  await expect(page.locator('h4').filter({ hasText: 'Güncel sonuçlar · sürüm 1' })).toBeAttached()
  await expect(page.locator('.lab-page')).toBeVisible()
  await expect.poll(() => page.locator('.lab-page canvas').evaluate((canvas: HTMLCanvasElement) => canvas.width)).toBeGreaterThan(0)
}

for (const theme of ['light', 'dark'] as const) test(`real canvas PDF, source anchors, zoom/rotation and history with OS ${theme} preference`, async ({ page }) => {
  await page.emulateMedia({ colorScheme: theme }); await page.setViewportSize({ width: 1700, height: 1100 })
  const data = await fixtures(page); await open(page)
  // The existing ThemeProvider keeps the approved Limely presentation light.
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light')
  expect(await page.evaluate(() => Reflect.get(globalThis, '__labPdfScriptExecuted'))).toBeUndefined()
  await expect(page.locator('iframe, embed, object')).toHaveCount(0)
  await page.getByRole('button', { name: /Belgede göster.*Sentetik ölçüm/ }).click()
  const anchor = page.getByTestId('lab-source-anchor'), canvas = page.locator('.lab-page canvas')
  await expect(anchor).toBeVisible()
  const original = await anchor.boundingBox(), originalCanvas = await canvas.boundingBox()
  expect(original).not.toBeNull(); expect(originalCanvas).not.toBeNull()
  expect(Math.abs((original!.x - originalCanvas!.x) / originalCanvas!.width - 0.1)).toBeLessThan(0.01)
  await page.getByLabel('Yakınlaştırma').selectOption('1.5')
  await expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThan(originalCanvas!.width * 1.4)
  await page.getByRole('button', { name: 'Sağa döndür' }).click()
  await expect(anchor).toBeVisible()
  const rotated = await anchor.boundingBox(), rotatedCanvas = await canvas.boundingBox()
  expect(Math.abs((rotated!.x - rotatedCanvas!.x) / rotatedCanvas!.width - 0.65)).toBeLessThan(0.01)
  await page.setViewportSize({ width: 1500, height: 1000 }); await expect(anchor).toBeVisible()
  await expect.poll(async () => {
    const resized = await anchor.boundingBox(), resizedCanvas = await canvas.boundingBox()
    return resized && resizedCanvas ? Math.abs((resized.y - resizedCanvas.y) / resizedCanvas.height - 0.1) : 1
  }).toBeLessThan(0.01)
  await page.getByRole('region', { name: 'Rapor sürüm geçmişi' }).getByRole('button', { name: /Sürüm 1 ·/ }).click()
  await expect(page.getByText('Eski sentetik sonuç')).toBeVisible()
  expect(data.requests.some(r => r.endsWith(`/versions/${labVersionId}`))).toBe(true)
  await expect(page.locator('.lab-page')).toBeVisible()
  await page.screenshot({ path: test.info().outputPath(`lab-os-${theme}.png`), fullPage: true })
  expect(data.external).toEqual([]); expect(data.errors).toEqual([]); expect(data.posts()).toBe(0)
})

test('real image decoding, canvas rendering and Blob cleanup on leaving the panel', async ({ page }) => {
  const png = await page.evaluate(() => {
    const canvas = document.createElement('canvas'); canvas.width = 600; canvas.height = 450
    const context = canvas.getContext('2d')!
    context.fillStyle = '#fff'; context.fillRect(0, 0, 600, 450)
    context.fillStyle = '#123'; context.font = '24px sans-serif'; context.fillText('SYNTHETIC IMAGE', 60, 100)
    return canvas.toDataURL('image/png').split(',')[1]!
  })
  await page.addInitScript(() => {
    const created: string[] = [], revoked: string[] = []
    Reflect.set(globalThis, '__labBlobLifecycle', { created, revoked })
    const create = URL.createObjectURL.bind(URL), revoke = URL.revokeObjectURL.bind(URL)
    URL.createObjectURL = blob => { const url = create(blob); created.push(url); return url }
    URL.revokeObjectURL = url => { revoked.push(url); revoke(url) }
  })
  const data = await fixtures(page, Buffer.from(png, 'base64')); await open(page)
  await expect(page.locator('.lab-page canvas')).toBeVisible()
  await page.getByRole('link', { name: 'Özet', exact: true }).click()
  await expect(page.locator('.lab-page canvas')).toHaveCount(0)
  await expect.poll(() => page.evaluate(() => {
    const state = Reflect.get(globalThis, '__labBlobLifecycle') as { created: string[]; revoked: string[] }
    return state.created.length > 0 && state.created.every(url => state.revoked.includes(url))
  })).toBe(true)
  expect(data.errors).toEqual([]); expect(data.external).toEqual([])
})

test('narrow screen keyboard review, explicit analysis, terminal refresh and permission loss', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 }); const data = await fixtures(page); await open(page)
  await page.getByRole('button', { name: 'Sonuç görünümü' }).focus(); await page.keyboard.press('Enter')
  await expect(page.getByRole('table', { name: 'Güncel sürümün sonuç taslağı' })).toBeVisible()
  await page.getByRole('button', { name: /Belgede göster.*Sentetik ölçüm/ }).click(); await expect(page.getByTestId('lab-source-anchor')).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Orijinal belge' })).toBeFocused()
  await page.getByRole('button', { name: 'Analizi başlat' }).dblclick(); await expect(page.getByText(/Bu oturumdaki iş: Kuyrukta/)).toBeVisible(); expect(data.posts()).toBe(1)
  data.finish(); await page.evaluate(() => window.dispatchEvent(new Event('focus')))
  await expect(page.getByText(/Bu oturumdaki iş: Çıkarım tamamlandı/)).toBeVisible()
  await page.getByRole('button', { name: 'Sonuç görünümü' }).click(); await expect(page.getByRole('heading', { name: 'Güncel sonuçlar · sürüm 2' })).toBeVisible()
  expect(data.requests.some(r => r.includes('/results?page=1&pageSize=10&versionNumber=2'))).toBe(true)
  const layout = await page.evaluate(() => ({ width: innerWidth, scroll: document.documentElement.scrollWidth,
    outside: [...document.querySelectorAll('body *')].map(el => ({ tag: el.tagName, css: String(el.className), right: el.getBoundingClientRect().right })).filter(el => el.right > innerWidth).slice(0, 20) }))
  expect(layout.scroll, JSON.stringify(layout.outside)).toBeLessThanOrEqual(layout.width)
  await page.screenshot({ path: test.info().outputPath('lab-narrow.png'), fullPage: true })
  data.deny(); await page.getByRole('button', { name: 'Güncel durumu yenile' }).click()
  await expect(page.getByRole('button', { name: 'Tahlil erişimini yeniden kontrol et' })).toBeVisible()
  await expect(page.getByText('Sentetik Laboratuvar')).toHaveCount(0); await expect(page.locator('canvas')).toHaveCount(0)
  expect(data.errors).toEqual([]); expect(data.external).toEqual([])
})
