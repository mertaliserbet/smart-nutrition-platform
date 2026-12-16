import { WebSessionError } from '../auth/webSessionApi'
import { isUuid } from '../relationships/relationshipApi'
import type { PagedResponse } from '../relationships/relationshipApi'

import type { LabDocumentSummary, LabReportSummaryResponse, LabResultResponse, LabResultHistoryItem, LabResultHistoryResponse, LabProcessingResponse, LabReportVersionInfo, LabReportVersionResponse, LabInsightResponse, LabReportVerificationResponse, PatchLabReportRequest, CreateManualLabReportRequest } from './labReport.types'
export type * from './labReport.types'
export const LAB_PAGE_SIZE = 10
export const invalidLabResponse = () => new WebSessionError(500, 'Tahlil yanıtı doğrulanamadı. İçerik gösterilmedi; yeniden kontrol edin.')
const positive = (v: unknown): v is number => Number.isSafeInteger(v) && (v as number) > 0 && (v as number) <= 2147483647
const text = (v: unknown, limit: number): v is string => typeof v === 'string' && !v.includes('\0') && [...v].length <= limit
const nullable = (v: unknown, check: (v: unknown) => boolean) => v === null || check(v)
const code = (v: unknown, values: readonly string[]) => typeof v === 'string' && values.includes(v)
const numeric = (v: unknown) => v === null || typeof v === 'number' && Number.isFinite(v)
const day = (v: unknown): v is string => typeof v === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(v) && +v.slice(0, 4) > 0 && Number.isFinite(Date.parse(v)) && new Date(v).toISOString().slice(0, 10) === v
const instant = (v: unknown): v is string => typeof v === 'string' && day(v.slice(0, 10)) && /^\d{4}-\d{2}-\d{2}T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d(?:\.\d{1,7})?(?:Z|[+-](?:0\d|1[0-3]):[0-5]\d|[+-]14:00)$/.test(v) && Number.isFinite(Date.parse(v))
const processing = ['queued', 'processing', 'succeeded', 'failed', 'cancelled'] as const
function object(value: unknown, keys: string) {
  if (!value || typeof value !== 'object' || Array.isArray(value) || Object.keys(value).sort().join(',') !== keys.split(',').sort().join(',')) throw invalidLabResponse()
  return value as Record<string, unknown>
}
function ids(...values: string[]) { if (values.some(v => !isUuid(v))) throw invalidLabResponse() }
function pageInput(page: number) { if (!positive(page) || (page - 1) * LAB_PAGE_SIZE > 2147483647) throw invalidLabResponse() }
function paged<T extends { id: string }>(value: unknown, page: number, read: (v: unknown) => T): PagedResponse<T> {
  const row = object(value, 'items,totalCount')
  if (!Array.isArray(row.items) || row.items.length > LAB_PAGE_SIZE || !Number.isSafeInteger(row.totalCount) || (row.totalCount as number) < 0 ||
    row.items.length > 0 && (row.totalCount as number) < (page - 1) * LAB_PAGE_SIZE + row.items.length) throw invalidLabResponse()
  const items = row.items.map(read)
  if (new Set(items.map(x => x.id)).size !== items.length) throw invalidLabResponse()
  return { items, totalCount: row.totalCount as number }
}
export function parseLabReport(value: unknown, clientId: string, reportId?: string): LabReportSummaryResponse {
  const row = object(value, 'id,clientId,source,labName,collectedAt,collectedDate,createdAt,updatedAt,versionNumber,processingStatus,verificationStatus,document')
  if (!isUuid(row.id) || row.clientId !== clientId || reportId && row.id !== reportId || !code(row.source, ['document', 'manual']) ||
    !nullable(row.labName, v => text(v, 200)) || !nullable(row.collectedAt, instant) || !nullable(row.collectedDate, day) || row.collectedAt !== null && row.collectedDate !== null ||
    !instant(row.createdAt) || !instant(row.updatedAt) || Date.parse(row.updatedAt) < Date.parse(row.createdAt) || !positive(row.versionNumber) ||
    !nullable(row.processingStatus, v => code(v, processing)) || !code(row.verificationStatus, ['unverified', 'verified', 'stale'])) throw invalidLabResponse()
  if (row.document !== null) {
    const d = object(row.document, 'id,originalFileName,mediaType,sizeBytes,pageCount,status')
    if (!isUuid(d.id) || !text(d.originalFileName, 32768) || !d.originalFileName.trim() || !code(d.mediaType, ['application/pdf', 'image/png', 'image/jpeg']) ||
      !positive(d.sizeBytes) || d.sizeBytes > 20 * 1024 * 1024 || !nullable(d.pageCount, v => positive(v) && v <= 20) ||
      !code(d.status, ['quarantined', 'clean', 'rejected', 'pending_deletion', 'deleted']) || row.source !== 'document') throw invalidLabResponse()
  }
  return row as LabReportSummaryResponse
}
export function parseLabResult(value: unknown, reportId: string, maxPages = 20): LabResultResponse {
  const row = object(value, 'id,labReportId,testCode,testName,rawValue,value,comparator,rawUnit,unit,rawReference,referenceLow,referenceHigh,sourceFlag,flag,sourceDate,sourceAt,dateRaw,dateKind,source,reviewStatus,reviewReason,warnings,sourceAnchors')
  if (!isUuid(row.id) || row.labReportId !== reportId || !['testCode', 'testName', 'unit'].every(k => nullable(row[k], v => text(v, 200))) ||
    !['rawValue', 'rawUnit', 'rawReference', 'sourceFlag', 'dateRaw', 'reviewReason'].every(k => nullable(row[k], v => text(v, 2000))) ||
    !['value', 'referenceLow', 'referenceHigh'].every(k => numeric(row[k])) || !nullable(row.comparator, v => code(v, ['equal', 'less_than', 'less_than_or_equal', 'greater_than', 'greater_than_or_equal'])) ||
    !code(row.flag, ['low', 'normal', 'high', 'unknown']) || !nullable(row.sourceDate, day) || !nullable(row.sourceAt, instant) || row.sourceDate !== null && row.sourceAt !== null ||
    !code(row.dateKind, ['collection', 'result', 'unknown']) || !code(row.source, ['pdf_text', 'ocr', 'manual']) || !code(row.reviewStatus, ['pending_review', 'accepted', 'excluded']) ||
    !Array.isArray(row.warnings) || row.warnings.length > 512 || row.warnings.some(v => !text(v, 128) || !/^[a-z][a-z0-9_]*$/.test(v)) ||
    !Array.isArray(row.sourceAnchors) || row.sourceAnchors.length > 10000 || row.source === 'manual' && row.sourceAnchors.length > 0) throw invalidLabResponse()
  for (const value of row.sourceAnchors) {
    const a = object(value, 'pageNumber,bbox')
    if (!positive(a.pageNumber) || a.pageNumber > maxPages || !Array.isArray(a.bbox) || a.bbox.length !== 4 ||
      a.bbox.some(v => typeof v !== 'number' || !Number.isFinite(v) || v < 0 || v > 1) || a.bbox[0] > a.bbox[2] || a.bbox[1] > a.bbox[3]) throw invalidLabResponse()
  }
  return row as LabResultResponse
}
function job(value: unknown, reportId: string, jobId?: string): LabProcessingResponse {
  const row = object(value, 'id,labReportId,status,createdAt,startedAt,completedAt,errorCode')
  if (!isUuid(row.id) || row.labReportId !== reportId || jobId && row.id !== jobId || !code(row.status, processing) || !instant(row.createdAt) ||
    !nullable(row.startedAt, instant) || !nullable(row.completedAt, instant) ||
    !nullable(row.errorCode, v => code(v, ['unsupported_document_layout', 'invalid_document', 'ocr_unavailable', 'processing_timeout', 'conflict', 'internal_error'])) ||
    typeof row.startedAt === 'string' && Date.parse(row.startedAt) < Date.parse(row.createdAt) || typeof row.completedAt === 'string' && Date.parse(row.completedAt) < Date.parse(row.createdAt) ||
    ['queued', 'processing'].includes(row.status as string) && (row.completedAt !== null || row.errorCode !== null) ||
    ['succeeded', 'failed', 'cancelled'].includes(row.status as string) && row.completedAt === null ||
    row.status === 'failed' && row.errorCode === null || row.status !== 'failed' && row.errorCode !== null || row.status === 'processing' && row.startedAt === null) throw invalidLabResponse()
  return row as LabProcessingResponse
}
function version(value: unknown, reportId: string): LabReportVersionInfo {
  const row = object(value, 'id,labReportId,versionNumber,createdAt')
  if (!isUuid(row.id) || row.labReportId !== reportId || !positive(row.versionNumber) || !instant(row.createdAt)) throw invalidLabResponse()
  return row as LabReportVersionInfo
}
async function request(path: string, signal: AbortSignal, expected: number | number[] = 200, token?: string, expectedVersionNumber?: number, payload?: object, method = 'POST') {
  signal.throwIfAborted()
  let response: Response
  try {
    response = await fetch(`/api/v1/${path}`, { method: token ? method : 'GET', signal, credentials: 'same-origin', cache: 'no-store', redirect: 'error',
      headers: { 'X-Profile-Context': 'dietitian', ...(token ? { 'X-CSRF-TOKEN': token, 'Content-Type': 'application/json' } : {}) },
      ...(token ? { body: JSON.stringify(payload ?? { expectedVersionNumber }) } : {}) })
  } catch { signal.throwIfAborted(); throw new WebSessionError(0, 'Tahlil sunucusuna ulaşılamadı. Bağlantınızı kontrol edin.') }
  signal.throwIfAborted()
  if (!(Array.isArray(expected) ? expected : [expected]).includes(response.status)) throw new WebSessionError(response.status,
    response.status === 401 ? 'Oturumunuz sona erdi. Yeniden giriş yapın.' : response.status === 403 ? 'Tahlil erişimi yok. Danışan tahlil paylaşım onayını veya bu raporun gizlenmesini mobil uygulamadan yönetir.'
      : response.status === 404 ? 'Tahlil kaynağı bulunamadı veya paylaşım erişimi sona erdi.' : response.status === 409 ? 'Rapor sürümü veya belge durumu değişti. Güncel kayıt yeniden okunmalıdır.'
        : response.status === 422 ? 'Alanları, satır inceleme kararlarını ve gerekli gerekçeleri kontrol edin. Manuel oluşturma için ayrıca onaylı amaç/sürüm gerekir.'
          : response.status === 413 ? 'Tahlil isteği izin verilen boyutu aşıyor.' : response.status === 429 ? 'Çok fazla istek yapıldı. Bir süre sonra yeniden kontrol edin.' : 'Tahlil işlemi tamamlanamadı. Yeniden kontrol edin.')
  return response
}
async function json(response: Response): Promise<unknown> { try { return await response.json() } catch { throw invalidLabResponse() } }
export async function getLabReports(clientId: string, page: number, signal: AbortSignal) {
  ids(clientId); pageInput(page)
  return paged(await json(await request(`dietitian/clients/${clientId}/lab-reports?page=${page}&pageSize=${LAB_PAGE_SIZE}`, signal)), page, value => parseLabReport(value, clientId))
}
export const LAB_HISTORY_PAGE_SIZE = 50
// The server selects the series (verified current versions, accepted rows, exact code+unit); the client only checks the shape.
export async function getLabResultHistory(clientId: string, testCode: string, unit: string, page: number, consistencyToken: string | undefined, signal: AbortSignal): Promise<LabResultHistoryResponse> {
  ids(clientId); if (!positive(page) || (page - 1) * LAB_HISTORY_PAGE_SIZE > 2147483647 || !text(testCode, 200) || !text(unit, 200)) throw invalidLabResponse()
  const query = new URLSearchParams({ testCode, unit, page: String(page), pageSize: String(LAB_HISTORY_PAGE_SIZE), ...(consistencyToken ? { consistencyToken } : {}) })
  const row = object(await json(await request(`dietitian/clients/${clientId}/lab-reports/result-history?${query}`, signal)), 'items,page,pageSize,totalCount,consistencyToken,analyteSource')
  if (row.page !== page || row.pageSize !== LAB_HISTORY_PAGE_SIZE || !Array.isArray(row.items) || row.items.length > LAB_HISTORY_PAGE_SIZE || !Number.isSafeInteger(row.totalCount) ||
    (row.totalCount as number) < (row.items.length && (page - 1) * LAB_HISTORY_PAGE_SIZE + row.items.length) || !text(row.consistencyToken, 64) || !row.consistencyToken ||
    consistencyToken && row.consistencyToken !== consistencyToken || !text(row.analyteSource, 200)) throw invalidLabResponse()
  const items = row.items.map(value => {
    const r = object(value, 'labReportId,labName,versionId,versionNumber,verifiedAt,resultId,testCode,testName,unit,rawValue,value,comparator,rawReference,referenceLow,referenceHigh,flag,sourceFlag,date,dateAt,dateKind,dateRaw,dateSource,warnings')
    if (!isUuid(r.labReportId) || !isUuid(r.versionId) || !isUuid(r.resultId) || !positive(r.versionNumber) || !instant(r.verifiedAt) || r.testCode !== testCode || r.unit !== unit ||
      !text(r.testName, 200) || !nullable(r.labName, v => text(v, 200)) || !['rawValue', 'rawReference', 'sourceFlag', 'dateRaw'].every(k => nullable(r[k], v => text(v, 2000))) ||
      !['value', 'referenceLow', 'referenceHigh'].every(k => numeric(r[k])) || !nullable(r.comparator, v => code(v, ['equal', 'less_than', 'less_than_or_equal', 'greater_than', 'greater_than_or_equal'])) ||
      !code(r.flag, ['low', 'normal', 'high', 'unknown']) || !nullable(r.date, day) || !nullable(r.dateAt, instant) || r.date !== null && r.dateAt !== null ||
      !code(r.dateKind, ['collection', 'result', 'unknown']) || !code(r.dateSource, ['result', 'report', 'none']) || (r.dateSource === 'none') !== (r.date === null && r.dateAt === null) ||
      !Array.isArray(r.warnings) || r.warnings.some(v => !text(v, 128))) throw invalidLabResponse()
    return r as LabResultHistoryItem
  })
  if (new Set(items.map(x => x.resultId)).size !== items.length) throw invalidLabResponse()
  return { ...(row as LabResultHistoryResponse), items }
}
export async function getLabReport(clientId: string, id: string, signal: AbortSignal) { ids(clientId, id); return parseLabReport(await json(await request(`lab-reports/${id}`, signal)), clientId, id) }
export async function getLabResults(reportId: string, page: number, versionNumber: number, signal: AbortSignal, maxPages = 20) {
  ids(reportId); pageInput(page); if (!positive(versionNumber)) throw invalidLabResponse()
  return paged(await json(await request(`lab-reports/${reportId}/results?page=${page}&pageSize=${LAB_PAGE_SIZE}&versionNumber=${versionNumber}`, signal)), page, value => parseLabResult(value, reportId, maxPages))
}
export async function startLabAnalysis(reportId: string, expectedVersionNumber: number, token: string, signal: AbortSignal) {
  ids(reportId); if (!positive(expectedVersionNumber) || !token) throw invalidLabResponse()
  return job(await json(await request(`lab-reports/${reportId}/analyses`, signal, 202, token, expectedVersionNumber)), reportId)
}
export async function getLabAnalysis(reportId: string, analysisId: string, signal: AbortSignal) { ids(reportId, analysisId); return job(await json(await request(`lab-reports/${reportId}/analyses/${analysisId}`, signal)), reportId, analysisId) }
export async function getLabVersions(reportId: string, page: number, signal: AbortSignal) {
  ids(reportId); pageInput(page)
  const result = paged(await json(await request(`lab-reports/${reportId}/versions?page=${page}&pageSize=${LAB_PAGE_SIZE}`, signal)), page, value => version(value, reportId))
  if (new Set(result.items.map(v => v.versionNumber)).size !== result.items.length || result.items.some((v, i) => i > 0 && v.versionNumber >= result.items[i - 1]!.versionNumber)) throw invalidLabResponse()
  return result
}
export async function getLabVersion(reportId: string, versionId: string, signal: AbortSignal): Promise<LabReportVersionResponse> {
  ids(reportId, versionId)
  const row = object(await json(await request(`lab-reports/${reportId}/versions/${versionId}`, signal)), 'id,labReportId,versionNumber,createdAt,reason,snapshot')
  const { snapshot, reason, ...info } = row, result = version(info, reportId), s = object(snapshot, 'labName,collectedAt,collectedDate,results')
  if (result.id !== versionId || !text(reason, 2000) || !reason.trim() || !nullable(s.labName, v => text(v, 200)) || !nullable(s.collectedAt, instant) ||
    !nullable(s.collectedDate, day) || s.collectedAt !== null && s.collectedDate !== null || !Array.isArray(s.results) || s.results.length > 1000) throw invalidLabResponse()
  const results = s.results.map(v => parseLabResult(v, reportId))
  if (new Set(results.map(r => r.id)).size !== results.length) throw invalidLabResponse()
  return { ...result, reason, snapshot: { labName: s.labName as string | null, collectedAt: s.collectedAt as string | null, collectedDate: s.collectedDate as string | null, results } }
}
export async function createManualLabReport(input: CreateManualLabReportRequest, token: string, signal: AbortSignal) {
  ids(input.clientId); if (!token) throw invalidLabResponse()
  return parseLabReport(await json(await request('lab-reports', signal, 201, token, undefined, input)), input.clientId)
}
export async function patchLabReport(clientId: string, reportId: string, input: PatchLabReportRequest, token: string, signal: AbortSignal) {
  ids(clientId, reportId); if (!positive(input.expectedVersionNumber) || !token) throw invalidLabResponse()
  return parseLabReport(await json(await request(`lab-reports/${reportId}`, signal, 200, token, undefined, input, 'PATCH')), clientId, reportId)
}
export async function restartLabReview(clientId: string, reportId: string, expectedVersionNumber: number, reason: string, token: string, signal: AbortSignal) {
  const resultChanges: PatchLabReportRequest['resultChanges'] = []
  let total: number | undefined, seen = 0
  const idsSeen = new Set<string>()
  for (let page = 1; ; page++) {
    const response = await getLabResults(reportId, page, expectedVersionNumber, signal)
    if (response.totalCount > 1000 || total !== undefined && response.totalCount !== total || response.items.some(row => idsSeen.has(row.id))) throw invalidLabResponse()
    total = response.totalCount
    for (const row of response.items) {
      idsSeen.add(row.id)
      if (row.reviewStatus !== 'pending_review') resultChanges.push({ operation: 'update', resultId: row.id, reviewStatus: 'pending_review', reviewReason: null })
    }
    seen += response.items.length
    if (seen === total) break
    if (response.items.length === 0 || seen > total) throw invalidLabResponse()
  }
  if (!resultChanges.length) throw new WebSessionError(409, 'Satırlar zaten inceleme bekliyor. Güncel sürümü inceleyin.')
  return patchLabReport(clientId, reportId, { expectedVersionNumber, reason, resultChanges }, token, signal)
}
export async function verifyLabReport(reportId: string, expectedVersionNumber: number, dietitianId: string, token: string, signal: AbortSignal): Promise<LabReportVerificationResponse> {
  ids(reportId, dietitianId); if (!positive(expectedVersionNumber) || !token) throw invalidLabResponse()
  const row = object(await json(await request(`lab-reports/${reportId}/verifications`, signal, [200, 201], token, expectedVersionNumber)), 'id,labReportId,versionId,versionNumber,dietitianId,createdAt')
  if (!isUuid(row.id) || row.labReportId !== reportId || !isUuid(row.versionId) || row.versionNumber !== expectedVersionNumber || row.dietitianId !== dietitianId || !instant(row.createdAt)) throw invalidLabResponse()
  return row as LabReportVerificationResponse
}
function insight(value: unknown, reportId: string, versionNumber: number): LabInsightResponse {
  const row = object(value, 'id,labReportId,versionId,versionNumber,createdAt,summary,method,modelVersion,limitations')
  if (!isUuid(row.id) || row.labReportId !== reportId || !isUuid(row.versionId) || row.versionNumber !== versionNumber || !instant(row.createdAt) || !text(row.summary, 8000) || !row.summary.trim() ||
    !code(row.method, ['expert_note', 'reference_rules']) || !nullable(row.modelVersion, v => text(v, 200)) || row.method === 'reference_rules' && row.modelVersion !== null ||
    !Array.isArray(row.limitations) || row.limitations.some(v => !text(v, 2000))) throw invalidLabResponse()
  return row as LabInsightResponse
}
export async function getLabInsights(reportId: string, versionNumber: number, page: number, signal: AbortSignal) {
  ids(reportId); pageInput(page); if (!positive(versionNumber)) throw invalidLabResponse()
  return paged(await json(await request(`lab-reports/${reportId}/insights?page=${page}&pageSize=${LAB_PAGE_SIZE}&versionNumber=${versionNumber}`, signal)), page, value => insight(value, reportId, versionNumber))
}
export async function createLabInsight(reportId: string, expectedVersionNumber: number, summary: string, token: string, signal: AbortSignal) {
  ids(reportId); if (!positive(expectedVersionNumber) || !token || !text(summary, 8000) || !summary.trim()) throw invalidLabResponse()
  return insight(await json(await request(`lab-reports/${reportId}/insights`, signal, 201, token, undefined, { expectedVersionNumber, summary })), reportId, expectedVersionNumber)
}
export async function getLabDocument(reportId: string, document: LabDocumentSummary, signal: AbortSignal): Promise<ArrayBuffer> {
  ids(reportId, document.id)
  if (document.status !== 'clean') throw new WebSessionError(409, 'Belge güvenlik taramasından geçmeden görüntülenemez.')
  const response = await request(`lab-reports/${reportId}/document`, signal)
  if (response.headers.get('Content-Type')?.split(';')[0] !== document.mediaType || response.headers.has('Content-Length') && Number(response.headers.get('Content-Length')) !== document.sizeBytes) throw invalidLabResponse()
  const reader = response.body?.getReader(); if (!reader) throw invalidLabResponse()
  const parts: Uint8Array[] = []; let length = 0
  try {
    while (true) {
      signal.throwIfAborted(); const { done, value } = await reader.read(); if (done) break
      length += value.byteLength; if (length > document.sizeBytes || length > 20 * 1024 * 1024) throw invalidLabResponse()
      parts.push(value)
    }
  } finally { await reader.cancel().catch(() => {}); reader.releaseLock() }
  signal.throwIfAborted(); if (length !== document.sizeBytes) throw invalidLabResponse()
  const result = new Uint8Array(length); let offset = 0; for (const part of parts) { result.set(part, offset); offset += part.length }
  const signature = document.mediaType === 'application/pdf' ? [37, 80, 68, 70, 45] : document.mediaType === 'image/png' ? [137, 80, 78, 71, 13, 10, 26, 10] : [255, 216, 255]
  if (signature.some((value, i) => result[i] !== value)) throw invalidLabResponse()
  return result.buffer
}
