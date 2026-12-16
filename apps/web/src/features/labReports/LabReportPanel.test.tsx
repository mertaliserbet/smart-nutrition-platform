import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
// The key-value cards read the same history endpoint; they have their own tests.
vi.mock('./LabKeyTrends', () => ({ LabKeyTrends: () => null }))
import { WorkspaceContext } from '../workspace/workspaceSession'
import { LabReportPanel } from './LabReportPanel'
import { labClientId, labExpertId, labJob, labJobId, labReport, labReportId, labResult, labTime, labVersion, labVersionId, otherLabClientId, otherLabReportId, syntheticLabPdf } from './labReportFixtures'
import type { LabReportSummaryResponse, LabResultResponse } from './labReportApi'

const resources = vi.hoisted(() => ({ items: [] as { destroy: ReturnType<typeof vi.fn>; cancel: ReturnType<typeof vi.fn>; render: ReturnType<typeof vi.fn> }[] }))
vi.mock('./labDocumentRenderer', async importOriginal => ({
  ...await importOriginal<typeof import('./labDocumentRenderer')>(),
  openLabPdf: vi.fn(async () => {
    const resource = { pages: 1, destroy: vi.fn(), cancel: vi.fn(), render: vi.fn(async (canvas: HTMLCanvasElement) => { canvas.width = 600; canvas.height = 450; canvas.style.width = '600px'; canvas.style.height = '450px' }) }
    resources.items.push(resource); return resource
  }),
}))
afterEach(() => { resources.items = []; vi.useRealTimers() })
const session = { token: 'synthetic-csrf', dietitianId: labExpertId, onFailure: vi.fn(() => false) }
function view(clientId = labClientId, token = session.token) { return <WorkspaceContext.Provider value={{ ...session, token }}><LabReportPanel clientId={clientId} /></WorkspaceContext.Provider> }
function fixture(options: { reports?: LabReportSummaryResponse[]; rows?: LabResultResponse[] } = {}) {
  let report = labReport(), analysis = labJob()
  const request = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const url = new URL(String(input), 'https://localhost'), path = url.pathname
    if (path.includes('/clients/')) { const owner = path.split('/clients/')[1]!.split('/')[0]!; return Response.json({ items: options.reports ?? [labReport({ clientId: owner })], totalCount: options.reports?.length ?? 1 }) }
    if (path.endsWith('/document')) return new Response(syntheticLabPdf().slice().buffer, { headers: { 'Content-Type': 'application/pdf' } })
    if (path.endsWith('/insights')) return Response.json({ items: [], totalCount: 0 })
    if (path.endsWith('/verifications')) return Response.json({ id: labExpertId, labReportId, versionId: labVersionId, versionNumber: 1, dietitianId: labExpertId, createdAt: labTime })
    if (path.endsWith('/results')) return Response.json({ items: (options.rows ?? [labResult()]).map(row => ({ ...row, labReportId: path.split('/')[4]! })), totalCount: options.rows?.length ?? 1 })
    if (path.endsWith('/versions')) { const { reason: _r, snapshot: _s, ...info } = labVersion(); return Response.json({ items: [info], totalCount: 1 }) }
    if (path.endsWith(`/versions/${labVersionId}`)) return Response.json(labVersion())
    if (path.endsWith('/analyses') && init?.method === 'POST') { report = { ...report, processingStatus: 'queued' }; return Response.json(analysis, { status: 202 }) }
    if (path.endsWith(`/analyses/${labJobId}`)) return Response.json(analysis)
    return Response.json(report)
  })
  return { request, complete: () => { analysis = labJob({ status: 'succeeded', startedAt: labTime, completedAt: labTime }); report = labReport({ versionNumber: 2, processingStatus: 'succeeded' }) }, fail: () => { analysis = labJob({ status: 'failed', startedAt: labTime, completedAt: labTime, errorCode: 'ocr_unavailable' }); report = { ...report, processingStatus: 'failed' } } }
}
async function open() {
  await userEvent.click(await screen.findByRole('button', { name: /Sentetik Laboratuvar.*sentetik-tahlil/ }))
  return screen.findByRole('region', { name: 'Güncel tahlil sonuçları' })
}
describe('live lab review panel', () => {
  it('loads only the authorized list until a report is selected, then shows draft/source/date/null information', async () => {
    const { request } = fixture({ rows: [labResult(), labResult({ id: otherLabClientId, testName: 'Nitel sentetik', rawValue: 'Negatif', value: null, comparator: null, unit: null, rawUnit: null, sourceAnchors: [], warnings: ['unknown_extraction_warning'] })] })
    render(view()); await screen.findByRole('button', { name: /Sentetik Laboratuvar.*sentetik-tahlil/ }); expect(request).toHaveBeenCalledTimes(1)
    const results = await open()
    expect(within(results).getByText('<0,10')).toBeVisible(); expect(within(results).getByText('Sayısal: < 0.1')).toBeVisible()
    expect(within(results).getAllByText('Kaynak işareti: L')).toHaveLength(2); expect(within(results).getAllByText('Sunucu bayrağı: Değerlendirilemedi')).toHaveLength(2)
    expect(within(results).getByText('Negatif')).toBeVisible(); expect(within(results).getByText('Sayısal: Bilinmiyor')).toBeVisible()
    expect(within(results).getByText('Kaynak konumu yok')).toBeVisible(); expect(within(results).getByText('unknown_extraction_warning')).toBeVisible()
    expect(within(results).getAllByText('Tarih anlamı bilinmiyor')).toHaveLength(2)
    expect(screen.getByRole('button', { name: 'Güncel sürümü doğrula' })).toBeEnabled()
    expect(screen.getByRole('button', { name: 'Manuel rapor oluştur' })).toBeEnabled()
  })
  it('opens an immutable history snapshot through versions/id without querying old current results', async () => {
    const { request } = fixture(); render(view()); await open()
    await userEvent.click(within(screen.getByRole('region', { name: 'Rapor sürüm geçmişi' })).getByRole('button', { name: /Sürüm 1 ·/ }))
    expect(await screen.findByText('Eski sentetik sonuç')).toBeVisible()
    expect(screen.getByText(/Bu geçmiş kayıt güncel sonuç tablosundan ayrıdır/)).toBeVisible()
    expect(request.mock.calls.some(([url]) => String(url).endsWith(`/versions/${labVersionId}`))).toBe(true)
    expect(request.mock.calls.filter(([url]) => String(url).includes('/results?')).every(([url]) => String(url).includes('versionNumber=1'))).toBe(true)
  })
  it('selects source anchors, rotates their original coordinates and releases renders on unmount', async () => {
    fixture(); const rendered = render(view()); const results = await open()
    await userEvent.click(within(results).getByRole('button', { name: /Belgede göster/ }))
    const anchor = await screen.findByTestId('lab-source-anchor'); expect(anchor).toHaveStyle({ left: '10%', top: '20%' })
    expect(screen.getByRole('heading', { name: 'Orijinal belge' })).toHaveFocus()
    await userEvent.click(screen.getByRole('button', { name: 'Sağa döndür' }))
    await waitFor(() => expect(screen.getByTestId('lab-source-anchor')).toHaveStyle({ left: '65%', top: '10%' }))
    expect(screen.getByRole('button', { name: 'Sağa döndür' })).toHaveFocus()
    const resource = resources.items.at(-1)!; rendered.unmount(); expect(resource.destroy).toHaveBeenCalled(); expect(resource.cancel).toHaveBeenCalled()
  })
  it('does not POST on selection, guards double clicks and polls the accepted job before loading a new version', async () => {
    const { request, complete } = fixture(); render(view()); await open()
    expect(request.mock.calls.some(([, o]) => o?.method === 'POST')).toBe(false)
    const button = screen.getByRole('button', { name: 'Analizi başlat' }); fireEvent.click(button); fireEvent.click(button)
    await screen.findByText(/Bu oturumdaki iş: Kuyrukta/)
    expect(request.mock.calls.filter(([, o]) => o?.method === 'POST')).toHaveLength(1)
    expect(screen.getByRole('button', { name: 'Analizi başlat' })).toBeDisabled()
    complete(); act(() => window.dispatchEvent(new Event('focus')))
    await screen.findByRole('heading', { name: 'Güncel sonuçlar · sürüm 2' })
    expect(request.mock.calls.some(([url]) => String(url).includes('/analyses/'+labJobId))).toBe(true)
    expect(request.mock.calls.some(([url]) => String(url).includes('/results?page=1&pageSize=10&versionNumber=2'))).toBe(true)
    expect(screen.getByText('Uzman doğrulaması yok')).toBeVisible()
  })
  it('does not invent a job ID for an already queued report', async () => {
    const { request } = fixture(); const original = request.getMockImplementation()!
    request.mockImplementation((url, init) => String(url).endsWith(labReportId) ? Promise.resolve(Response.json(labReport({ processingStatus: 'queued' }))) : original(url, init))
    render(view()); await open(); expect(screen.getByText(/İş kimliği bu oturumda bilinmiyor/)).toBeVisible()
    act(() => window.dispatchEvent(new Event('focus'))); await waitFor(() => expect(request.mock.calls.filter(([url]) => String(url).endsWith(labReportId)).length).toBeGreaterThan(1))
    expect(request.mock.calls.some(([url]) => String(url).includes('/analyses'))).toBe(false)
  })
  it('reconciles an ambiguous POST using metadata without an automatic retry', async () => {
    const { request } = fixture(); const original = request.getMockImplementation()!
    request.mockImplementation((url, init) => init?.method === 'POST' ? Promise.reject(new TypeError('Synthetic network loss')) : original(url, init))
    render(view()); await open(); await userEvent.click(screen.getByRole('button', { name: 'Analizi başlat' }))
    expect(await screen.findByText(/Başlatma isteğinin sonucu doğrulanamadı/)).toBeVisible()
    await screen.findByRole('region', { name: 'Güncel tahlil sonuçları' }); act(() => window.dispatchEvent(new Event('focus')))
    await waitFor(() => expect(request.mock.calls.filter(([url]) => String(url).endsWith(labReportId)).length).toBeGreaterThan(1))
    expect(request.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1)
  })
  it.each([
    [422, /otomatik çıkarım koşullarını karşılamıyor.*İş başlatılmadı/],
    [429, /kotası doldu.*İş başlatılmadı/],
  ])('reports a definite %i start refusal without calling it an unknown outcome or retrying', async (status, text) => {
    const { request } = fixture(); const original = request.getMockImplementation()!
    request.mockImplementation((url, init) => init?.method === 'POST' ? Promise.resolve(Response.json({}, { status })) : original(url, init))
    render(view()); await open(); await userEvent.click(screen.getByRole('button', { name: 'Analizi başlat' }))
    expect(await screen.findByText(text)).toBeVisible()
    expect(screen.queryByText(/Başlatma isteğinin sonucu doğrulanamadı/)).toBeNull()
    expect(request.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1)
  })
  it('keeps the preceding job failure visible after a later successful extraction', async () => {
    const { fail, complete } = fixture(); render(view()); await open(); await userEvent.click(screen.getByRole('button', { name: 'Analizi başlat' }))
    await screen.findByText(/Bu oturumdaki iş: Kuyrukta/); fail(); act(() => window.dispatchEvent(new Event('focus')))
    expect(await screen.findByText(/Önceki çıkarım hatası: Çıkarım servisi şu anda kullanılamıyor/)).toBeVisible()
    complete(); act(() => window.dispatchEvent(new Event('focus'))); await screen.findByRole('heading', { name: 'Güncel sonuçlar · sürüm 2' })
    expect(screen.getByText(/Önceki çıkarım hatası:/)).toBeVisible()
  })
  it('clears results on 409 and requires an explicit new-version reload', async () => {
    const { request, complete } = fixture(); const original = request.getMockImplementation()!
    request.mockImplementation((url, init) => String(url).includes('/results?')
      ? Promise.resolve(Response.json({ items: [labResult({ rawValue: String(url).includes('page=2&') ? 'Eski ikinci sayfa' : '<0,10' })], totalCount: 11 })) : original(url, init))
    render(view()); await open()
    await userEvent.click(within(screen.getByRole('navigation', { name: 'Güncel sonuçlar' })).getByRole('button', { name: /Sonraki/ }))
    expect(await screen.findByText('Eski ikinci sayfa')).toBeVisible()
    let conflict = true
    request.mockImplementation((url, init) => {
      if (conflict && String(url).includes('/results?')) { conflict = false; complete(); return Promise.resolve(new Response(null, { status: 409 })) }
      return original(url, init)
    })
    await userEvent.click(screen.getByRole('button', { name: 'Güncel durumu yenile' }))
    expect(await screen.findByText(/Eski sonuç sayfası kaldırıldı/)).toBeVisible(); expect(screen.queryByText('Eski ikinci sayfa')).not.toBeInTheDocument()
    expect(screen.getByText(/Güncel sürüm 2/)).toBeVisible(); expect(screen.queryByRole('region', { name: 'Güncel tahlil sonuçları' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Güncel sürümü yükle' }))
    expect(await screen.findByText('<0,10')).toBeVisible()
    expect(request.mock.calls.some(([url]) => String(url).includes('/results?page=1&pageSize=10&versionNumber=2'))).toBe(true)
    expect(request.mock.calls.some(([url]) => String(url).includes('/results?page=2&pageSize=10&versionNumber=2'))).toBe(false)
    expect(request.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false)
  })
  it.each([401, 403, 404])('clears the entire panel for %s from a document read; only 401 uses session failure', async status => {
    const { request } = fixture(); const original = request.getMockImplementation()!; session.onFailure.mockClear()
    request.mockImplementation((url, init) => String(url).endsWith('/document') ? Promise.resolve(new Response(null, { status })) : original(url, init))
    render(view()); await open().catch(() => undefined)
    await screen.findByRole('button', { name: 'Tahlil erişimini yeniden kontrol et' })
    expect(screen.queryByText('Sentetik Laboratuvar')).not.toBeInTheDocument(); expect(screen.queryByText('<0,10')).not.toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Rapor sürüm geçmişi' })).not.toBeInTheDocument()
    expect(session.onFailure.mock.calls.length > 0).toBe(status === 401)
  })
  it('separates an authorized empty list from network errors and malformed responses', async () => {
    const { request } = fixture({ reports: [] }); const result = render(view())
    expect(await screen.findByText('Paylaşılan rapor yok')).toBeVisible(); result.unmount()
    request.mockRejectedValue(new TypeError('Synthetic loss')); render(view())
    expect(await screen.findByRole('alert')).toHaveTextContent('Tahlil sunucusuna ulaşılamadı'); expect(screen.queryByText('Paylaşılan rapor yok')).not.toBeInTheDocument()
  })
  it('aborts old reads and ignores delayed responses on client/session changes', async () => {
    const { request } = fixture(); let release!: (response: Response) => void
    request.mockImplementationOnce(() => new Promise(resolve => { release = resolve }))
    const result = render(view()); await waitFor(() => expect(request).toHaveBeenCalledTimes(1)); const oldSignal = request.mock.calls[0]![1]!.signal!
    result.rerender(view(otherLabClientId, 'another-synthetic-csrf'))
    await screen.findByRole('button', { name: /Sentetik Laboratuvar.*sentetik-tahlil/ }); expect(oldSignal.aborted).toBe(true)
    await act(async () => release(Response.json({ items: [labReport({ labName: 'Eski özel rapor' })], totalCount: 1 })))
    expect(screen.queryByText('Eski özel rapor')).not.toBeInTheDocument()
  })
  it('discards delayed old-report results when a different report is selected', async () => {
    const { request } = fixture({ reports: [labReport(), labReport({ id: otherLabReportId, labName: 'İkinci sentetik laboratuvar' })] })
    const original = request.getMockImplementation()!; let release!: (response: Response) => void
    request.mockImplementation((url, init) => String(url).includes(`${labReportId}/results?`) ? new Promise(resolve => { release = resolve }) : String(url).endsWith(otherLabReportId) ? Promise.resolve(Response.json(labReport({ id: otherLabReportId, labName: 'İkinci sentetik laboratuvar' }))) : String(url).includes(otherLabReportId+'/versions') ? Promise.resolve(Response.json({ items: [], totalCount: 0 })) : original(url, init))
    render(view()); await userEvent.click(await screen.findByRole('button', { name: /Sentetik Laboratuvar.*sentetik-tahlil/ }))
    await waitFor(() => expect(release).toBeDefined()); await userEvent.click(screen.getByRole('button', { name: /İkinci sentetik laboratuvar.*sentetik-tahlil/ }))
    await screen.findByRole('region', { name: 'Güncel tahlil sonuçları' })
    await act(async () => release(Response.json({ items: [labResult({ rawValue: 'Eski raporun özel sonucu' })], totalCount: 1 })))
    expect(screen.queryByText('Eski raporun özel sonucu')).not.toBeInTheDocument()
  })
  it('removes hidden-tab health data and renderer resources, then reauthorizes on return', async () => {
    const { request } = fixture(); render(view()); await open(); await waitFor(() => expect(resources.items.length).toBeGreaterThan(0))
    const resource = resources.items.at(-1)!, calls = request.mock.calls.length
    Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'hidden' }); fireEvent(document, new Event('visibilitychange'))
    expect(screen.queryByText('Sentetik Laboratuvar')).not.toBeInTheDocument(); expect(screen.queryByText('<0,10')).not.toBeInTheDocument()
    expect(resource.destroy).toHaveBeenCalled(); act(() => window.dispatchEvent(new Event('focus'))); expect(request).toHaveBeenCalledTimes(calls)
    request.mockResolvedValue(new Response(null, { status: 403 }))
    Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'visible' }); fireEvent(document, new Event('visibilitychange'))
    await screen.findByRole('button', { name: 'Tahlil erişimini yeniden kontrol et' }); expect(screen.queryByText('<0,10')).not.toBeInTheDocument()
  })
  it.each(['client', 'session', 'report', 'hidden', 'access'])('clears sensitive correction and note drafts on %s change', async change => {
    const { request } = fixture({ reports: [labReport(), labReport({ id: otherLabReportId, labName: 'İkinci sentetik laboratuvar' })] })
    const original = request.getMockImplementation()!
    request.mockImplementation((url, init) => String(url).endsWith(labReportId) ? Promise.resolve(Response.json(labReport({ verificationStatus: 'verified' }))) : original(url, init))
    const result = render(view()); await open()
    await userEvent.click(screen.getByRole('button', { name: 'Güncel sürümü doğrula' })); await screen.findByText('Bu içerik sürümü doğrulandı.')
    await userEvent.click(screen.getByRole('button', { name: 'Rapor bilgilerini düzelt' }))
    await userEvent.clear(screen.getByLabelText('Laboratuvar adı')); await userEvent.type(screen.getByLabelText('Laboratuvar adı'), 'Hassas sentetik düzeltme')
    await userEvent.click(screen.getByRole('button', { name: 'Güncel sürüme not yaz' }))
    await userEvent.type(screen.getByLabelText(/Uzman notu · taslak sürüm/), 'Hassas sentetik uzman notu')
    if (change === 'client') result.rerender(view(otherLabClientId))
    if (change === 'session') result.rerender(view(labClientId, 'new-synthetic-session'))
    if (change === 'report') await userEvent.click(screen.getByRole('button', { name: /İkinci sentetik laboratuvar.*sentetik-tahlil/ }))
    if (change === 'hidden') { Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'hidden' }); fireEvent(document, new Event('visibilitychange')) }
    if (change === 'access') { request.mockResolvedValue(new Response(null, { status: 403 })); await userEvent.click(screen.getByRole('button', { name: 'Güncel durumu yenile' })); await screen.findByRole('button', { name: 'Tahlil erişimini yeniden kontrol et' }) }
    expect(screen.queryByDisplayValue('Hassas sentetik düzeltme')).not.toBeInTheDocument()
    expect(screen.queryByDisplayValue('Hassas sentetik uzman notu')).not.toBeInTheDocument()
    if (change === 'hidden') { Object.defineProperty(document, 'visibilityState', { configurable: true, value: 'visible' }); fireEvent(document, new Event('visibilitychange')) }
    result.unmount()
  })
  it('aborts delayed note writes when the session changes and never shows their response', async () => {
    const { request } = fixture(), original = request.getMockImplementation()!
    let release!: (response: Response) => void, signal!: AbortSignal
    request.mockImplementation((url, init) => init?.method === 'POST' && String(url).endsWith('/insights') ? new Promise(resolve => { release = resolve; signal = init.signal as AbortSignal })
      : String(url).endsWith(labReportId) ? Promise.resolve(Response.json(labReport({ verificationStatus: 'verified' }))) : original(url, init))
    const result = render(view()); await open(); await userEvent.click(screen.getByRole('button', { name: 'Güncel sürümü doğrula' })); await screen.findByText('Bu içerik sürümü doğrulandı.'); await userEvent.click(screen.getByRole('button', { name: 'Güncel sürüme not yaz' }))
    await userEvent.type(screen.getByLabelText(/Uzman notu · taslak sürüm/), 'Geç gelen sentetik not'); await userEvent.click(screen.getByRole('button', { name: 'Notu ekle' }))
    await waitFor(() => expect(release).toBeDefined()); result.rerender(view(labClientId, 'new-synthetic-session'))
    expect(signal.aborted).toBe(true)
    await act(async () => release(Response.json({ id: labExpertId, labReportId, versionId: labVersionId, versionNumber: 1, createdAt: labTime, summary: 'Geç gelen sentetik not', method: 'expert_note', modelVersion: null, limitations: [] }, { status: 201 })))
    expect(screen.queryByText('Geç gelen sentetik not')).not.toBeInTheDocument(); expect(screen.queryByText('Not sürüme eklendi.')).not.toBeInTheDocument()
  })
})
