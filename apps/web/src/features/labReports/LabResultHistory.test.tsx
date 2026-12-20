import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
// The key-value cards read the same history endpoint; they have their own tests.
vi.mock('./LabKeyTrends', () => ({ LabKeyTrends: () => null }))
import { WorkspaceContext } from '../workspace/workspaceSession'
import { LabReportPanel } from './LabReportPanel'
import { labClientId, labExpertId, labReport, labReportId, labTime, labVersionId, otherLabClientId, otherLabReportId } from './labReportFixtures'
import type { LabResultHistoryItem } from './labReportApi'

// Route-mocked DOM tests only; the real React → API chain is validated separately against a synthetic backend.
const session = { token: 'synthetic-csrf', dietitianId: labExpertId, onFailure: vi.fn(() => false) }
const view = (clientId = labClientId, token = session.token) => <WorkspaceContext.Provider value={{ ...session, token }}><LabReportPanel clientId={clientId} /></WorkspaceContext.Provider>
const label = 'Analit ve birim'
const glucose = '2345-7|mg/dL'
let n = 0
function item(overrides: Partial<LabResultHistoryItem> = {}): LabResultHistoryItem {
  n += 1
  return { labReportId, labName: 'Sentetik Laboratuvar', versionId: labVersionId, versionNumber: 3, verifiedAt: labTime, resultId: `77777777-7777-4777-8777-${String(n).padStart(12, '0')}`,
    testCode: '2345-7', testName: 'Glucose [Mass/volume] in Serum or Plasma', unit: 'mg/dL', rawValue: '90', value: 90, comparator: 'equal', rawReference: '70-100', referenceLow: 70, referenceHigh: 100,
    flag: 'normal', sourceFlag: null, date: '2026-01-10', dateAt: null, dateKind: 'collection', dateRaw: null, dateSource: 'report', warnings: [], ...overrides }
}
const page = (items: LabResultHistoryItem[], pageNumber = 1, totalCount = items.length, consistencyToken = 'token-a') =>
  Response.json({ items, page: pageNumber, pageSize: 50, totalCount, consistencyToken, analyteSource: 'loinc-ucum-2026-12-01-v2' })
function fixture(history: (url: URL) => Response | Promise<Response>) {
  return vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input), 'https://localhost')
    if (url.pathname.endsWith('/result-history')) { init?.signal?.throwIfAborted(); return history(url) }
    if (url.pathname.includes('/clients/')) return Response.json({ items: [labReport()], totalCount: 1 })
    if (url.pathname.endsWith('/insights') || url.pathname.endsWith('/versions') || url.pathname.endsWith('/results')) return Response.json({ items: [], totalCount: 0 })
    return Response.json(labReport())
  })
}
const historyCalls = (request: ReturnType<typeof fixture>) => request.mock.calls.map(([u]) => new URL(String(u), 'https://localhost')).filter(u => u.pathname.endsWith('/result-history'))
afterEach(() => { vi.restoreAllMocks(); Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'visible' }) })

describe('cross-report lab result history', () => {
  it('reads nothing until an exact analyte/unit is chosen, then shows raw values, dates and plots only exact dated numbers', async () => {
    const request = fixture(() => page([item(), item({ rawValue: '<70', value: 70, comparator: 'less_than' }), item({ rawValue: 'Negatif', value: null, comparator: null }),
      item({ rawValue: '0', value: 0, date: '2026-02-01' }), item({ rawValue: '95', value: 95, date: null, dateKind: 'unknown', dateSource: 'none' })]))
    render(view()); await screen.findByRole('button', { name: /Sentetik Laboratuvar/ })
    expect(historyCalls(request)).toHaveLength(0); expect(screen.getByText('Karşılaştırma için bir analit ve birim seçin.')).toBeVisible()
    await userEvent.selectOptions(screen.getByLabelText(label), glucose)
    const table = await screen.findByRole('table', { name: /5 sonuç/ })
    const [url] = historyCalls(request)
    expect(url!.pathname).toBe(`/api/v1/dietitian/clients/${labClientId}/lab-reports/result-history`)
    expect(Object.fromEntries(url!.searchParams)).toEqual({ testCode: '2345-7', unit: 'mg/dL', page: '1', pageSize: '50' })
    for (const raw of ['<70', 'Negatif', '0', '95']) expect(within(table).getByText(raw)).toBeVisible()
    expect(within(table).getByText('Sayısal: < 70 mg/dL')).toBeVisible(); expect(within(table).getByText('Sayısal: Bilinmiyor')).toBeVisible()
    expect(within(table).getAllByText('Grafikte gösterilmedi')).toHaveLength(3)
    expect(within(table).getByText(/Tarih anlamı bilinmiyor · Tarih bilinmiyor/)).toBeVisible()
    expect(within(table).getAllByText(/Sürüm 3 · Doğrulama/)).toHaveLength(5)
    expect(screen.getByRole('img', { name: /2 sonuç, 10\.01\.2026 90 mg\/dL; 01\.02\.2026 0 mg\/dL/ })).toBeVisible()
    expect(screen.getByText(/Grafikte 2 kesin sayısal sonuç var; diğer 3 satır yalnız tabloda/)).toBeVisible()
  })

  it('shows empty, error and unparseable responses explicitly without leaking stale rows', async () => {
    let mode = 'empty'
    fixture(() => mode === 'empty' ? page([]) : mode === 'bad' ? page([item({ unit: 'mmol/L' })]) : new Response(null, { status: 500 }))
    render(view()); await userEvent.selectOptions(await screen.findByLabelText(label), glucose)
    expect(await screen.findByText('Karşılaştırılabilir sonuç yok')).toBeVisible()
    mode = 'bad'; await userEvent.selectOptions(screen.getByLabelText(label), '2345-7|mg/dL'); await userEvent.selectOptions(screen.getByLabelText(label), ''); await userEvent.selectOptions(screen.getByLabelText(label), glucose)
    expect(await screen.findByText(/Tahlil yanıtı doğrulanamadı/)).toBeVisible(); expect(screen.queryByRole('table')).toBeNull()
  })

  it('sends the consistency token on later pages and restarts from page 1 when the series changed', async () => {
    const rows = Array.from({ length: 50 }, (_, i) => item({ rawValue: `p1-${i}`, value: i }))
    let changed = false
    const request = fixture(url => {
      if (url.searchParams.get('page') === '2') return changed ? new Response(null, { status: 409 }) : page([item({ rawValue: 'p2-0' })], 2, 51)
      return page(changed ? [item({ rawValue: 'fresh' })] : rows, 1, changed ? 1 : 51, changed ? 'token-b' : 'token-a')
    })
    render(view()); await userEvent.selectOptions(await screen.findByLabelText(label), glucose); await screen.findByText('p1-0')
    await userEvent.click(screen.getByRole('button', { name: /Sonraki\s*karşılaştırma sayfası/ })); await screen.findByText('p2-0')
    expect(historyCalls(request).at(-1)!.searchParams.get('consistencyToken')).toBe('token-a')
    await userEvent.click(screen.getByRole('button', { name: /Önceki\s*karşılaştırma sayfası/ })); await screen.findByText('p1-0')
    changed = true; await userEvent.click(screen.getByRole('button', { name: /Sonraki\s*karşılaştırma sayfası/ }))
    expect(await screen.findByText('fresh')).toBeVisible(); expect(screen.getByText(/ilk sayfadan yeniden okundu/)).toBeVisible()
    expect(screen.queryByText('p1-0')).toBeNull(); expect(screen.queryByText('p2-0')).toBeNull(); expect(screen.getByText('Sayfa 1 · 1 sonuç')).toBeVisible()
  })

  it('opens the source report through the existing review details', async () => {
    const request = fixture(() => page([item({ labReportId: otherLabReportId })]))
    render(view()); await userEvent.selectOptions(await screen.findByLabelText(label), glucose)
    await userEvent.click(await screen.findByRole('button', { name: /Raporu aç/ }))
    await waitFor(() => expect(request.mock.calls.some(([u]) => String(u).endsWith(`/lab-reports/${otherLabReportId}`))).toBe(true))
  })

  it.each(['client', 'session'] as const)('drops a late response after a %s change', async change => {
    let release!: (r: Response) => void
    fixture(url => url.pathname.includes(labClientId) ? new Promise<Response>(resolve => { release = resolve }) : page([]))
    const result = render(view()); await userEvent.selectOptions(await screen.findByLabelText(label), glucose)
    await screen.findByText('Karşılaştırma okunuyor…')
    result.rerender(change === 'client' ? view(otherLabClientId) : view(labClientId, 'new-synthetic-session'))
    release(page([item({ rawValue: 'late-old-client' })]))
    await screen.findByText('Karşılaştırma için bir analit ve birim seçin.')
    expect(screen.queryByText('late-old-client')).toBeNull(); expect(screen.getByLabelText(label)).toHaveValue('')
  })

  it('clears the comparison on access loss and in a hidden tab', async () => {
    let status = 200
    fixture(() => status === 200 ? page([item({ rawValue: 'secret-row' })]) : new Response(null, { status }))
    render(view()); await userEvent.selectOptions(await screen.findByLabelText(label), glucose); await screen.findByText('secret-row')
    Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'hidden' }); fireEvent(document, new Event('visibilitychange'))
    expect(screen.queryByText('secret-row')).toBeNull()
    Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'visible' }); fireEvent(document, new Event('visibilitychange'))
    status = 403; await userEvent.selectOptions(await screen.findByLabelText(label), glucose)
    expect(await screen.findByRole('button', { name: 'Tahlil erişimini yeniden kontrol et' })).toBeVisible()
    expect(screen.queryByText('secret-row')).toBeNull(); expect(screen.queryByLabelText(label)).toBeNull()
  })
})
