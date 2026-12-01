import { describe, expect, it, vi } from 'vitest'
import { getLabAnalysis, getLabDocument, getLabReport, getLabReports, getLabResults, getLabVersion, getLabVersions, parseLabReport, parseLabResult, startLabAnalysis, restartLabReview } from './labReportApi'
import { labClientId, labJob, labJobId, labReport, labReportId, labResult, labVersion, labVersionId, otherLabClientId, syntheticLabPdf } from './labReportFixtures'

const signal = () => new AbortController().signal
describe('canonical live lab API', () => {
  it('starts a new review using one version-fenced PATCH after reading every result page', async () => {
    const first = Array.from({ length: 10 }, (_, i) => labResult({ id: `88888888-8888-4888-8888-${String(i).padStart(12, '0')}`, reviewStatus: 'accepted' }))
    const last = labResult({ reviewStatus: 'excluded', reviewReason: 'Sentetik eski gerekçe' })
    const request = vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, init) => init?.method === 'PATCH' ? Response.json(labReport({ versionNumber: 2, verificationStatus: 'stale' }))
      : Response.json({ items: String(url).includes('page=1&') ? first : [last], totalCount: 11 }))
    await restartLabReview(labClientId, labReportId, 1, 'Yeni ilişki incelemesi', 'synthetic-csrf', signal())
    expect(request).toHaveBeenCalledTimes(3)
    const payload = JSON.parse(request.mock.calls[2]![1]!.body as string)
    expect(payload).toMatchObject({ expectedVersionNumber: 1, reason: 'Yeni ilişki incelemesi' }); expect(payload.resultChanges).toHaveLength(11)
    expect(payload.resultChanges[10]).toEqual({ operation: 'update', resultId: last.id, reviewStatus: 'pending_review', reviewReason: null })
  })
  it('uses only approved cookie/profile paths and CSRF on explicit analysis POST', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockImplementation(async (url, options) => {
      if (String(url).includes('/analyses')) return Response.json(labJob(), { status: options?.method === 'POST' ? 202 : 200 })
      if (String(url).endsWith(`/versions/${labVersionId}`)) return Response.json(labVersion())
      if (String(url).includes('/versions?')) { const { snapshot: _s, reason: _r, ...info } = labVersion(); return Response.json({ items: [info], totalCount: 1 }) }
      if (String(url).includes('/results?')) return Response.json({ items: [labResult()], totalCount: 1 })
      return Response.json(String(url).includes('/clients/') ? { items: [labReport()], totalCount: 1 } : labReport())
    })
    const abort = signal()
    await getLabReports(labClientId, 1, abort); await getLabReport(labClientId, labReportId, abort)
    await getLabResults(labReportId, 1, 1, abort); await getLabVersions(labReportId, 1, abort); await getLabVersion(labReportId, labVersionId, abort)
    await startLabAnalysis(labReportId, 1, 'synthetic-csrf', abort); await getLabAnalysis(labReportId, labJobId, abort)
    expect(request.mock.calls.every(([, o]) => o?.credentials === 'same-origin' && o.cache === 'no-store' && o.redirect === 'error' && o.signal === abort && (o.headers as Record<string, string>)['X-Profile-Context'] === 'dietitian')).toBe(true)
    const posts = request.mock.calls.filter(([, o]) => o?.method === 'POST'); expect(posts).toHaveLength(1)
    expect(posts[0]![1]?.body).toBe('{"expectedVersionNumber":1}')
    expect((posts[0]![1]!.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('synthetic-csrf')
    expect(request.mock.calls.every(([, o]) => !Object.hasOwn(o?.headers ?? {}, 'Authorization'))).toBe(true)
    expect(request.mock.calls[2]![0]).toBe(`/api/v1/lab-reports/${labReportId}/results?page=1&pageSize=10&versionNumber=1`)
  })
  it.each(['foreignClient', 'wrongReport', 'date', 'offset', 'bothDates', 'enum', 'nullMissing', 'extra', 'document', 'size', 'pageCount'])('rejects malformed metadata %s', scenario => {
    const row = labReport()
    if (scenario === 'foreignClient') row.clientId = otherLabClientId
    if (scenario === 'wrongReport') row.id = otherLabClientId
    if (scenario === 'date') row.collectedDate = '2026-02-30'
    if (scenario === 'offset') row.collectedAt = '2026-11-30T10:00:00'
    if (scenario === 'bothDates') { row.collectedAt = '2026-11-30T10:00:00Z'; row.collectedDate = '2026-11-30' }
    if (scenario === 'enum') Reflect.set(row, 'verificationStatus', 'completed')
    if (scenario === 'nullMissing') Reflect.deleteProperty(row, 'labName')
    if (scenario === 'extra') Reflect.set(row, 'extractionJson', 'SYNTHETIC')
    if (scenario === 'document') Reflect.set(row.document!, 'status', 'safe')
    if (scenario === 'size') row.document!.sizeBytes = 21 * 1024 * 1024
    if (scenario === 'pageCount') row.document!.pageCount = 21
    expect(() => parseLabReport(row, labClientId, labReportId)).toThrow()
  })
  it('preserves null, zero, inequalities, qualitative values and independent source flags', () => {
    expect(parseLabResult(labResult({ value: 0, rawValue: '0', comparator: 'equal' }), labReportId).value).toBe(0)
    const qualitative = parseLabResult(labResult({ value: null, comparator: null, rawValue: 'Negatif', unit: null, referenceLow: null, referenceHigh: null }), labReportId)
    expect(qualitative.value).toBeNull(); expect(qualitative.rawValue).toBe('Negatif')
    const row = parseLabResult(labResult(), labReportId); expect(row.comparator).toBe('less_than'); expect(row.sourceFlag).toBe('L'); expect(row.flag).toBe('unknown')
  })
  it.each(['foreign', 'nonfinite', 'numberString', 'date', 'offset', 'bothDates', 'comparator', 'flag', 'review', 'anchorPage', 'anchorBox', 'reversedBox', 'manualAnchor', 'warning', 'extra'])('rejects malformed result %s', scenario => {
    const row = labResult()
    if (scenario === 'foreign') row.labReportId = otherLabClientId
    if (scenario === 'nonfinite') row.value = Infinity
    if (scenario === 'numberString') Reflect.set(row, 'value', '0.1')
    if (scenario === 'date') row.sourceDate = '2026-02-30'
    if (scenario === 'offset') row.sourceAt = '2026-11-30T10:00:00'
    if (scenario === 'bothDates') { row.sourceDate = '2026-11-30'; row.sourceAt = '2026-11-30T10:00:00Z' }
    if (scenario === 'comparator') Reflect.set(row, 'comparator', 'less')
    if (scenario === 'flag') Reflect.set(row, 'flag', 'healthy')
    if (scenario === 'review') Reflect.set(row, 'reviewStatus', 'verified')
    if (scenario === 'anchorPage') row.sourceAnchors[0]!.pageNumber = 2
    if (scenario === 'anchorBox') row.sourceAnchors[0]!.bbox[2] = 1.1
    if (scenario === 'reversedBox') row.sourceAnchors[0]!.bbox = [0.8, 0.2, 0.1, 0.5]
    if (scenario === 'manualAnchor') row.source = 'manual'
    if (scenario === 'warning') row.warnings = ['health value 123']
    if (scenario === 'extra') Reflect.set(row, 'position', 0)
    expect(() => parseLabResult(row, labReportId, 1)).toThrow()
  })
  it.each(['duplicate', 'count', 'pageSize', 'extra'])('validates paged response %s', async scenario => {
    const body = { items: [labReport()], totalCount: 1 }
    if (scenario === 'duplicate') { body.items.push(labReport()); body.totalCount = 2 }
    if (scenario === 'count') body.totalCount = 0
    if (scenario === 'pageSize') { body.items = Array.from({ length: 11 }, () => labReport()); body.totalCount = 11 }
    if (scenario === 'extra') Reflect.set(body, 'patient', {})
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(body))
    await expect(getLabReports(labClientId, 1, signal())).rejects.toMatchObject({ status: 500 })
  })
  it('rejects foreign jobs, snapshots and mismatched history result identities', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValue(Response.json(labJob({ labReportId: otherLabClientId })))
    await expect(getLabAnalysis(labReportId, labJobId, signal())).rejects.toMatchObject({ status: 500 })
    request.mockResolvedValue(Response.json(labVersion({ id: otherLabClientId })))
    await expect(getLabVersion(labReportId, labVersionId, signal())).rejects.toMatchObject({ status: 500 })
    const snapshot = labVersion(); snapshot.snapshot.results[0]!.labReportId = otherLabClientId
    request.mockResolvedValue(Response.json(snapshot))
    await expect(getLabVersion(labReportId, labVersionId, signal())).rejects.toMatchObject({ status: 500 })
  })
  it('reads bounded original bytes through the same authorized endpoint and rejects bad content', async () => {
    const document = labReport().document!, bytes = syntheticLabPdf()
    const request = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => new Response(bytes.slice().buffer, { headers: { 'Content-Type': 'application/pdf', 'Content-Length': String(bytes.length) } }))
    expect(Array.from(new Uint8Array(await getLabDocument(labReportId, document, signal())))).toEqual(Array.from(bytes))
    expect(request.mock.calls[0]![0]).toBe(`/api/v1/lab-reports/${labReportId}/document`)
    request.mockResolvedValue(new Response(bytes.slice().buffer, { headers: { 'Content-Type': 'text/html' } }))
    await expect(getLabDocument(labReportId, document, signal())).rejects.toMatchObject({ status: 500 })
    request.mockResolvedValue(new Response(new Uint8Array(bytes.length + 1), { headers: { 'Content-Type': 'application/pdf' } }))
    await expect(getLabDocument(labReportId, document, signal())).rejects.toMatchObject({ status: 500 })
    await expect(getLabDocument(labReportId, { ...document, status: 'quarantined' }, signal())).rejects.toMatchObject({ status: 409 })
  })
  it('does not start a fetch for an aborted operation or invent missing job IDs', async () => {
    const request = vi.spyOn(globalThis, 'fetch'), controller = new AbortController(); controller.abort()
    await expect(getLabReports(labClientId, 1, controller.signal)).rejects.toThrow(); expect(request).not.toHaveBeenCalled()
    await expect(getLabAnalysis(labReportId, '', signal())).rejects.toMatchObject({ status: 500 }); expect(request).not.toHaveBeenCalled()
  })
})
