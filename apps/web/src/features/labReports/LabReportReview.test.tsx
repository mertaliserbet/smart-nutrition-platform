import { act, fireEvent, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { WorkspaceContext } from '../workspace/workspaceSession'
import { LabPanelScope } from './labPanelScope'
import { LabReportEditor } from './LabReportEditor'
import { LabResultTable } from './LabResultTable'
import { LabReportInsights } from './LabReportInsights'
import { ManualLabReportForm } from './ManualLabReportForm'
import { labClientId, labExpertId, labReport, labReportId, labResult, labTime, labVersionId } from './labReportFixtures'

const refresh = vi.fn(), onFailure = vi.fn(() => false)
const session = { token: 'synthetic-csrf', dietitianId: labExpertId, onFailure }
const scope = { signal: new AbortController().signal, onFailure }
function editor(report = labReport()) {
  return <WorkspaceContext.Provider value={session}><LabPanelScope.Provider value={scope}><LabReportEditor clientId={labClientId} reportId={labReportId} report={report} rows={[labResult()]} refresh={refresh} busy={false} /></LabPanelScope.Provider></WorkspaceContext.Provider>
}
function notes(report = labReport({ verificationStatus: 'verified' }), historicalVersion?: number) {
  return <WorkspaceContext.Provider value={session}><LabPanelScope.Provider value={scope}><LabReportInsights reportId={labReportId} report={report} historicalVersion={historicalVersion} refresh={refresh} busy={false} verifiedHere /></LabPanelScope.Provider></WorkspaceContext.Provider>
}
const proof = { id: labExpertId, labReportId, versionId: labVersionId, versionNumber: 1, dietitianId: labExpertId, createdAt: labTime }
const note = (versionNumber = 1, summary = 'Sentetik sürüm notu') => ({ id: labExpertId, labReportId, versionId: labVersionId, versionNumber, createdAt: labTime, summary, method: 'expert_note', modelVersion: null, limitations: [] })

describe('lab correction and verification forms', () => {
  it('shows source unit and location uncertainty before expert review and opens the same source row', async () => {
    const row = labResult({ rawUnit: 'pg/L', unit: 'pg/L', source: 'ocr', reviewStatus: 'pending_review', flag: 'unknown',
      warnings: ['external_extraction_unverified', 'source_unit_unverified', 'source_location_unverified'] })
    const onSource = vi.fn()
    render(<LabResultTable results={[row]} onSource={onSource} />)
    expect(screen.getByText(/ng\/L ile pg\/L/)).toBeVisible()
    expect(screen.getByText(/Satırın kesin konumu doğrulanmadı/)).toBeVisible()
    expect(screen.getByText('İnceleme bekliyor')).toBeVisible()
    expect(screen.getByText('OCR / belge çıkarımı')).toBeVisible()
    await userEvent.click(screen.getByRole('button', { name: /Belgede göster/ }))
    expect(onSource).toHaveBeenCalledWith(row)
  })
  it('creates a document-free draft only on explicit save and does not verify it', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(labReport({ source: 'manual', document: null }), { status: 201 }))
    const created = vi.fn()
    render(<WorkspaceContext.Provider value={session}><LabPanelScope.Provider value={scope}><ManualLabReportForm clientId={labClientId} onCreated={created} /></LabPanelScope.Provider></WorkspaceContext.Provider>)
    await userEvent.click(screen.getByRole('button', { name: 'Manuel rapor oluştur' })); expect(request).not.toHaveBeenCalled()
    await userEvent.type(screen.getByLabelText('Test adı'), 'Sentetik manuel test'); await userEvent.type(screen.getByLabelText('Ham sonuç'), '0')
    await userEvent.type(screen.getByLabelText('Sayısal değer'), '0'); await userEvent.click(screen.getByRole('button', { name: 'Manuel raporu kaydet' }))
    await waitFor(() => expect(created).toHaveBeenCalledWith(labReportId))
    expect(request).toHaveBeenCalledTimes(1)
    expect(JSON.parse(request.mock.calls[0]![1]!.body as string)).toMatchObject({ clientId: labClientId, results: [{ testName: 'Sentetik manuel test', rawValue: '0', value: 0, dateKind: 'unknown', unit: null }] })
    expect(screen.queryByDisplayValue('Sentetik manuel test')).not.toBeInTheDocument()
  })

  it('does not treat another relationship verification as permission to write notes', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json({ items: [], totalCount: 0 }))
    render(<WorkspaceContext.Provider value={session}><LabPanelScope.Provider value={scope}><LabReportInsights reportId={labReportId} report={labReport({ verificationStatus: 'verified' })} refresh={refresh} busy={false} /></LabPanelScope.Provider></WorkspaceContext.Provider>)
    expect(screen.getByRole('button', { name: 'Güncel sürüme not yaz' })).toBeDisabled()
    expect(screen.getByText(/Önceki diyetisyenin doğrulaması devralınmaz/)).toBeVisible()
    await screen.findByText('Bu ilişki ve sürümde not yok.')
  })
  it('clears nullable metadata explicitly while omitting untouched fields', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(labReport({ labName: null, versionNumber: 2 })))
    render(editor()); await userEvent.click(screen.getByRole('button', { name: 'Rapor bilgilerini düzelt' }))
    expect(screen.getByLabelText('Laboratuvar adı')).toHaveFocus()
    await userEvent.clear(screen.getByLabelText('Laboratuvar adı')); await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Sentetik düzeltme')
    await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' }))
    await screen.findByText(/Düzeltme kaydedildi/)
    expect(request).toHaveBeenCalledTimes(1)
    expect(JSON.parse(request.mock.calls[0]![1]!.body as string)).toEqual({ expectedVersionNumber: 1, reason: 'Sentetik düzeltme', labName: null })
    expect(request.mock.calls[0]![1]).toMatchObject({ method: 'PATCH', cache: 'no-store', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': session.token } })
  })
  it('saves an explicit warned row decision without resubmitting extraction or unchanged numeric data', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(labReport({ versionNumber: 2 })))
    render(editor()); await userEvent.click(screen.getByRole('button', { name: /Düzelt \/ incele/ }))
    await userEvent.selectOptions(screen.getByLabelText('İnceleme kararı'), 'accepted')
    await userEvent.type(screen.getByLabelText(/İnceleme gerekçesi/), 'Sentetik uyarı incelendi')
    await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Satır incelendi')
    await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' })); await screen.findByText(/Düzeltme kaydedildi/)
    expect(JSON.parse(request.mock.calls[0]![1]!.body as string)).toEqual({ expectedVersionNumber: 1, reason: 'Satır incelendi', resultChanges: [{ operation: 'update', resultId: labResult().id, reviewStatus: 'accepted', reviewReason: 'Sentetik uyarı incelendi' }] })
    expect(request.mock.calls.some(([url]) => String(url).endsWith('/verifications'))).toBe(false)
  })
  it('requires an explicit catalog choice and preserves numeric data while identifying the test and unit', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(labReport({ versionNumber: 2 })))
    render(editor()); await userEvent.click(screen.getByRole('button', { name: /Düzelt \/ incele/ }))
    expect(screen.getByLabelText('Doğrulanmış test ve birim')).toHaveValue('')
    await userEvent.selectOptions(screen.getByLabelText('Doğrulanmış test ve birim'), '2276-4|ug/L')
    expect(screen.getByLabelText('Test adı', { exact: true })).toHaveValue('Ferritin [Mass/volume] in Serum or Plasma')
    expect(screen.getByLabelText('Test kodu', { exact: true })).toHaveValue('2276-4')
    expect(screen.getByLabelText('Birim', { exact: true })).toHaveValue('ug/L')
    expect(screen.getByLabelText('Sayısal değer', { exact: true })).toHaveValue('0.1')
    expect(screen.getByLabelText('Referans alt sınır', { exact: true })).toHaveValue('0')
    expect(screen.getByLabelText('İnceleme kararı')).toHaveValue('pending_review')
    expect(request).not.toHaveBeenCalled()
    await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Sentetik test ve birim açıkça seçildi')
    await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' }))
    await screen.findByText(/Düzeltme kaydedildi/)
    const change = JSON.parse(request.mock.calls[0]![1]!.body as string).resultChanges[0]
    expect(change).toMatchObject({ testCode: '2276-4', testName: 'Ferritin [Mass/volume] in Serum or Plasma', unit: 'ug/L' })
    expect(change).not.toHaveProperty('value'); expect(change).not.toHaveProperty('referenceLow')
    expect(request.mock.calls.some(([url]) => String(url).endsWith('/verifications'))).toBe(false)
  })
  it('adds a manual zero with raw inequality and keeps unknown fields null', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(labReport({ versionNumber: 2 })))
    render(editor()); await userEvent.click(screen.getByRole('button', { name: 'Satır ekle' }))
    await userEvent.type(screen.getByLabelText('Test adı'), 'Sentetik test'); await userEvent.type(screen.getByLabelText('Ham sonuç'), '<0,10')
    await userEvent.type(screen.getByLabelText('Sayısal değer'), '0'); await userEvent.selectOptions(screen.getByLabelText('Sayısal karşılaştırıcı'), 'less_than')
    await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Sentetik ekleme'); await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' }))
    await screen.findByText(/Düzeltme kaydedildi/)
    const input = JSON.parse(request.mock.calls[0]![1]!.body as string).resultChanges[0]
    expect(input).toMatchObject({ operation: 'add', rawValue: '<0,10', value: 0, comparator: 'less_than', unit: null, sourceDate: null, sourceAt: null, dateKind: 'unknown' })
    expect(input).not.toHaveProperty('source'); expect(input).not.toHaveProperty('reviewStatus')
  })
  it('refuses a numeric edit that would silently lose precision', async () => {
    const request = vi.spyOn(globalThis, 'fetch')
    render(editor()); await userEvent.click(screen.getByRole('button', { name: 'Satır ekle' }))
    await userEvent.type(screen.getByLabelText('Sayısal değer'), '9007199254740993')
    await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Sentetik sayı'); await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('kayıpsız gösterilemiyor'); expect(request).not.toHaveBeenCalled()
  })
  it('requires an exclusion reason and sends only the canonical exclude fields', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(labReport({ versionNumber: 2 })))
    render(editor()); await userEvent.click(screen.getByRole('button', { name: /Gerekçeli dışla/ })); await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Sentetik dışlama')
    await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' })); expect(request).not.toHaveBeenCalled()
    await userEvent.type(screen.getByLabelText(/İnceleme gerekçesi/), 'Yinelenen sentetik satır'); await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' }))
    await screen.findByText(/Düzeltme kaydedildi/)
    expect(JSON.parse(request.mock.calls[0]![1]!.body as string).resultChanges).toEqual([{ operation: 'exclude', resultId: labResult().id, reviewReason: 'Yinelenen sentetik satır' }])
  })
  it('keeps a 409 draft tied to its original version and requires explicit dismissal', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(null, { status: 409 }))
    const rendered = render(editor()); await userEvent.click(screen.getByRole('button', { name: 'Rapor bilgilerini düzelt' }))
    await userEvent.clear(screen.getByLabelText('Laboratuvar adı')); await userEvent.type(screen.getByLabelText('Laboratuvar adı'), 'Korunacak sentetik taslak')
    await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Sentetik gerekçe'); await userEvent.click(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' }))
    expect(await screen.findByText(/Sürüm çakışması/)).toBeVisible()
    rendered.rerender(editor(labReport({ versionNumber: 2, labName: 'Yeni sunucu sürümü' })))
    expect(screen.getByLabelText('Laboratuvar adı')).toHaveValue('Korunacak sentetik taslak')
    expect(screen.getByRole('button', { name: 'Düzeltmeyi kaydet' })).toBeDisabled(); expect(request).toHaveBeenCalledTimes(1)
    await userEvent.click(screen.getByRole('button', { name: 'Taslağı kapat ve temizle' })); await userEvent.click(screen.getByRole('button', { name: 'Rapor bilgilerini düzelt' }))
    expect(screen.getByLabelText('Laboratuvar adı')).toHaveValue('Yeni sunucu sürümü')
  })
  it('does not retry an ambiguous PATCH and ignores a delayed response after unmount', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockRejectedValue(new TypeError('Synthetic network loss'))
    const rendered = render(editor()); await userEvent.click(screen.getByRole('button', { name: 'Rapor bilgilerini düzelt' }))
    await userEvent.clear(screen.getByLabelText('Laboratuvar adı')); await userEvent.type(screen.getByLabelText('Değişiklik gerekçesi'), 'Sentetik')
    const save = screen.getByRole('button', { name: 'Düzeltmeyi kaydet' }); fireEvent.click(save); fireEvent.click(save)
    expect(await screen.findByText(/İşlemin sonucu doğrulanamadı/)).toBeVisible(); expect(request).toHaveBeenCalledTimes(1)
    expect(screen.getByLabelText('Değişiklik gerekçesi')).toHaveValue('Sentetik')
    let release!: (value: Response) => void; request.mockImplementation(() => new Promise(resolve => { release = resolve }))
    fireEvent.click(save); await waitFor(() => expect(release).toBeDefined()); const signal = request.mock.calls[1]![1]!.signal!
    rendered.unmount(); expect(signal.aborted).toBe(true); refresh.mockClear()
    await act(async () => release(Response.json(labReport({ versionNumber: 2 })))); expect(refresh).not.toHaveBeenCalled()
  })
  it.each([200, 201])('verifies only on a separate explicit action and accepts proof status %s', async status => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(proof, { status }))
    render(editor()); expect(request).not.toHaveBeenCalled()
    await userEvent.click(screen.getByRole('button', { name: 'Güncel sürümü doğrula' })); await screen.findByText('Bu içerik sürümü doğrulandı.')
    expect(request.mock.calls[0]![0]).toBe(`/api/v1/lab-reports/${labReportId}/verifications`)
    expect(JSON.parse(request.mock.calls[0]![1]!.body as string)).toEqual({ expectedVersionNumber: 1 })
  })
})

describe('version bound insight forms', () => {
  function fixture() {
    return vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => {
      if (init?.method === 'POST') { const body = JSON.parse(init.body as string); return Response.json(note(body.expectedVersionNumber, body.summary), { status: 201 }) }
      const version = Number(new URL(String(url), 'https://localhost').searchParams.get('versionNumber'))
      return Response.json({ items: [note(version)], totalCount: 11 })
    })
  }
  it('pages notes only for the displayed version and isolates historical notes from current writing', async () => {
    const request = fixture(); const rendered = render(notes(labReport({ versionNumber: 2, verificationStatus: 'verified' }), 1))
    await screen.findByText('Sentetik sürüm notu'); expect(screen.getByRole('button', { name: 'Güncel sürüme not yaz' })).toBeDisabled()
    await userEvent.click(screen.getByRole('button', { name: /Sonraki/ }))
    await waitFor(() => expect(request.mock.calls.some(([url]) => String(url).includes('page=2&pageSize=10&versionNumber=1'))).toBe(true))
    rendered.rerender(notes(labReport({ versionNumber: 2, verificationStatus: 'verified' })))
    await screen.findByText('Uzman notu · sürüm 2')
    expect(request.mock.calls.at(-1)![0]).toContain('page=1&pageSize=10&versionNumber=2')
    expect(screen.queryByText('Uzman notu · sürüm 1')).not.toBeInTheDocument()
  })
  it('counts 8000 Unicode code points and never accepts client method or author fields', async () => {
    const request = fixture(); render(notes()); await screen.findByText('Sentetik sürüm notu')
    await userEvent.click(screen.getByRole('button', { name: 'Güncel sürüme not yaz' }))
    const input = screen.getByLabelText(/Uzman notu · taslak sürüm/); expect(input).toHaveFocus()
    const text = '🧪'.repeat(8000); fireEvent.change(input, { target: { value: text + 'a' } }); await userEvent.click(screen.getByRole('button', { name: 'Notu ekle' }))
    expect(request.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(0)
    fireEvent.change(input, { target: { value: text } }); await userEvent.click(screen.getByRole('button', { name: 'Notu ekle' }))
    await screen.findByText('Not sürüme eklendi.')
    const posts = request.mock.calls.filter(([, init]) => init?.method === 'POST'); expect(posts).toHaveLength(1)
    expect(JSON.parse(posts[0]![1]!.body as string)).toEqual({ expectedVersionNumber: 1, summary: text })
  })
  it.each([409, 0])('keeps the note draft on conflict or uncertain result %s without retry', async status => {
    const request = fixture(), original = request.getMockImplementation()!
    request.mockImplementation((url, init) => init?.method === 'POST' ? status ? Promise.resolve(new Response(null, { status })) : Promise.reject(new TypeError('Synthetic loss')) : original(url, init))
    const rendered = render(notes()); await screen.findByText('Sentetik sürüm notu'); await userEvent.click(screen.getByRole('button', { name: 'Güncel sürüme not yaz' }))
    await userEvent.type(screen.getByLabelText(/Uzman notu · taslak sürüm/), 'Korunacak sentetik not'); await userEvent.click(screen.getByRole('button', { name: 'Notu ekle' }))
    await screen.findByText(status ? /Sürüm çakışması/ : /İşlemin sonucu doğrulanamadı/)
    expect(screen.getByLabelText(/Uzman notu · taslak sürüm/)).toHaveValue('Korunacak sentetik not')
    rendered.rerender(notes(labReport({ versionNumber: 2, verificationStatus: 'stale' })))
    expect(screen.getByRole('button', { name: 'Notu ekle' })).toBeDisabled()
    expect(request.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1)
  })
  it('does not offer notes on an unverified or stale version', async () => {
    fixture(); const rendered = render(notes(labReport())); await screen.findByText('Sentetik sürüm notu')
    expect(screen.getByRole('button', { name: 'Güncel sürüme not yaz' })).toBeDisabled()
    rendered.rerender(notes(labReport({ verificationStatus: 'stale' })))
    expect(screen.getByRole('button', { name: 'Güncel sürüme not yaz' })).toBeDisabled()
  })
})
