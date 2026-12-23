import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { WorkspaceContext } from '../workspace/workspaceSession'
import { labAnalyteOptions } from './labAnalyteCatalog'
import { LabReportPanel } from './LabReportPanel'
import { labClientId, labExpertId, labReport, labReportId, labTime, labVersionId } from './labReportFixtures'
import type { LabResultHistoryItem } from './labReportApi'

// Synthetic values only.
const session = { token: 'synthetic-csrf', dietitianId: labExpertId, onFailure: vi.fn(() => false) }
const view = () => <WorkspaceContext.Provider value={session}><LabReportPanel clientId={labClientId} /></WorkspaceContext.Provider>
let n = 0
function item(testCode: string, unit: string, overrides: Partial<LabResultHistoryItem> = {}): LabResultHistoryItem {
  n += 1
  return { labReportId, labName: 'Sentetik Laboratuvar', versionId: labVersionId, versionNumber: 1, verifiedAt: labTime, resultId: `88888888-8888-4888-8888-${String(n).padStart(12, '0')}`,
    testCode, testName: 'Sentetik analit', unit, rawValue: '90', value: 90, comparator: 'equal', rawReference: '70-100', referenceLow: 70, referenceHigh: 100,
    flag: 'normal', sourceFlag: null, date: '2026-01-10', dateAt: null, dateKind: 'collection', dateRaw: null, dateSource: 'report', warnings: [], ...overrides }
}
const page = (items: LabResultHistoryItem[], pageNumber = 1, totalCount = items.length) =>
  Response.json({ items, page: pageNumber, pageSize: 50, totalCount, consistencyToken: 'token-a', analyteSource: 'loinc-ucum-2026-12-01-v2' })
function fixture(history: (url: URL) => Response) {
  return vi.spyOn(globalThis, 'fetch').mockImplementation(async input => {
    const url = new URL(String(input), 'https://localhost')
    if (url.pathname.endsWith('/result-history')) return history(url)
    if (url.pathname.includes('/clients/')) return Response.json({ items: [labReport()], totalCount: 1 })
    return Response.json(labReport())
  })
}
const historyCalls = (request: ReturnType<typeof fixture>) => request.mock.calls.map(([u]) => new URL(String(u), 'https://localhost')).filter(u => u.pathname.endsWith('/result-history'))
afterEach(() => { vi.restoreAllMocks() })

describe('key lab value trends', () => {
  it('shows the latest value, change, flag and laboratory range per key value and leaves missing values empty', async () => {
    const request = fixture(url => {
      const code = url.searchParams.get('testCode'), unit = url.searchParams.get('unit')!
      if (code === '2345-7') return page([item(code, unit, { rawValue: '92', value: 92 }), item(code, unit, { rawValue: '118', value: 118, flag: 'high', date: '2026-04-02' })])
      if (code === '2132-9') return page([item(code, unit, { rawValue: '<150', value: 150, comparator: 'less_than' })])
      return page([])
    })
    render(view())
    const region = await screen.findByRole('region', { name: 'Öne çıkan değerler' })
    const glucose = await within(region).findByRole('button', { name: /Glukoz sonuçlarını/ })
    expect(within(glucose).getByText('118')).toBeVisible(); expect(within(glucose).getByText('Yüksek')).toBeVisible()
    expect(within(glucose).getByText('↑ +26 mg/dL · önceki 10.01.2026')).toBeVisible()
    expect(within(glucose).getByText('Son: 02.04.2026 · Referans 70-100')).toBeVisible()
    expect(within(glucose).getByRole('img', { name: /Glukoz: 2 sonuç/ })).toBeVisible()
    expect(within(region).getByRole('button', { name: /B12 vitamini/ })).toHaveTextContent('grafikte gösterilebilecek kesin sayısal ve tarihli değer yok')
    // Codes outside the shared manifest are never requested; their cards stay empty.
    // Cards ask only for catalog codes; a code the catalog lacks stays an empty card without a request.
    expect(historyCalls(request).every(url => labAnalyteOptions.some(option => option.code === url.searchParams.get('testCode')))).toBe(true)
    for (const title of ['HbA1c', 'Total kolesterol', 'LDL kolesterol', 'HDL kolesterol', 'Trigliserid', 'Ferritin'])
      expect(within(region).getByRole('heading', { name: title }).parentElement).toHaveTextContent('Henüz sonuç yok')
  })

  it('shows values as recorded instead of rounding them onto a range limit', async () => {
    fixture(url => {
      const code = url.searchParams.get('testCode'), unit = url.searchParams.get('unit')!
      if (code === '2345-7') return page([item(code, unit, { rawValue: '100,1', value: 100.1, flag: 'high' }), item(code, unit, { rawValue: '100,4', value: 100.4, flag: 'high', date: '2026-04-02' })])
      if (code === '3016-3') return page([item(code, unit, { rawValue: '0,012', value: .012, flag: 'low' }), item(code, unit, { rawValue: '0,008', value: .008, flag: 'low', date: '2026-04-02' })])
      return page([])
    })
    render(view())
    const glucose = await screen.findByRole('button', { name: /Glukoz sonuçlarını/ }), tsh = screen.getByRole('button', { name: /TSH sonuçlarını/ })
    expect(within(glucose).getByText('100,4')).toBeVisible(); expect(within(glucose).getByText(/^↑ \+0,3 mg\/dL/)).toBeVisible()
    expect(within(tsh).getByText('0,008')).toBeVisible(); expect(within(tsh).getByText(/^↓ −0,004 /)).toBeVisible()
  })

  it('reads the newest page of a long series with the consistency token', async () => {
    const request = fixture(url => url.searchParams.get('testCode') !== '3016-3' ? page([])
      : url.searchParams.get('page') === '2' ? page([item('3016-3', 'm[IU]/L', { rawValue: '2,1', value: 2.1, date: '2026-05-01' })], 2, 51)
        : page(Array.from({ length: 50 }, () => item('3016-3', 'm[IU]/L', { value: 1.5 })), 1, 51))
    render(view())
    const tsh = await screen.findByRole('button', { name: /TSH sonuçlarını/ })
    expect(within(tsh).getByText('2,1')).toBeVisible()
    expect(historyCalls(request).find(url => url.searchParams.get('testCode') === '3016-3' && url.searchParams.get('page') === '2')!.searchParams.get('consistencyToken')).toBe('token-a')
  })

  it('opens the chosen value in the cross-report comparison', async () => {
    fixture(url => url.searchParams.get('testCode') === '2276-4' && url.searchParams.get('unit') === 'ug/L' ? page([item('2276-4', 'ug/L', { rawValue: '35', value: 35 })]) : page([]))
    render(view())
    await userEvent.click(await screen.findByRole('button', { name: /Ferritin sonuçlarını/ }))
    expect(screen.getByLabelText('Analit ve birim')).toHaveValue('2276-4|ug/L')
    expect(await screen.findByRole('table', { name: /1 sonuç/ })).toBeVisible()
  })
})
