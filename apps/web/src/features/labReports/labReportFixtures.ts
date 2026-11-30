// Synthetic fixtures shared by DOM and real-browser tests. No real patient data.
import type { LabProcessingResponse, LabReportSummaryResponse, LabReportVersionResponse, LabResultResponse } from './labReport.types.js'

export const labClientId = '11111111-1111-4111-8111-111111111111'
export const otherLabClientId = '33333333-3333-4333-8333-333333333333'
export const labReportId = '44444444-4444-4444-8444-444444444444'
export const otherLabReportId = '44444444-4444-4444-8444-444444444445'
export const labVersionId = '55555555-5555-4555-8555-555555555555'
export const labJobId = '66666666-6666-4666-8666-666666666666'
export const labExpertId = '22222222-2222-4222-8222-222222222222'
export const labTime = '2026-11-30T10:00:00Z'
export function syntheticLabPdf(activeContent = false): Uint8Array {
  const content = 'BT /F1 20 Tf 40 240 Td (SYNTHETIC LAB REPORT) Tj 0 -40 Td (S01   0.10 mg/L   0 - 2) Tj ET'
  const objects = [
    `<< /Type /Catalog /Pages 2 0 R ${activeContent ? '/OpenAction 6 0 R' : ''} >>`,
    '<< /Type /Pages /Kids [3 0 R] /Count 1 >>',
    '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 300] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>',
    '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>', `<< /Length ${content.length} >>\nstream\n${content}\nendstream`,
    ...(activeContent ? ["<< /S /JavaScript /JS (globalThis.__labPdfScriptExecuted=true;app.alert('SYNTHETIC');) >>"] : []),
  ]
  let result = '%PDF-1.7\n'; const offsets = [0]
  objects.forEach((object, index) => { offsets.push(result.length); result += `${index + 1} 0 obj\n${object}\nendobj\n` })
  const xref = result.length
  result += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n${offsets.slice(1).map(offset => `${String(offset).padStart(10, '0')} 00000 n \n`).join('')}trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF`
  return new TextEncoder().encode(result)
}
export function labReport(overrides: Partial<LabReportSummaryResponse> = {}): LabReportSummaryResponse {
  return { id: labReportId, clientId: labClientId, source: 'document', labName: 'Sentetik Laboratuvar', collectedAt: null, collectedDate: null,
    createdAt: labTime, updatedAt: labTime, versionNumber: 1, processingStatus: null, verificationStatus: 'unverified',
    document: { id: '77777777-7777-4777-8777-777777777777', originalFileName: 'sentetik-tahlil.pdf', mediaType: 'application/pdf', sizeBytes: syntheticLabPdf().byteLength, pageCount: 1, status: 'clean' }, ...overrides }
}
export function labResult(overrides: Partial<LabResultResponse> = {}): LabResultResponse {
  return { id: '88888888-8888-4888-8888-888888888888', labReportId, testCode: 'S01', testName: 'Sentetik ölçüm', rawValue: '<0,10', value: 0.1,
    comparator: 'less_than', rawUnit: 'mg/L', unit: 'mg/L', rawReference: '0 - 2', referenceLow: 0, referenceHigh: 2, sourceFlag: 'L', flag: 'unknown',
    sourceDate: null, sourceAt: null, dateRaw: null, dateKind: 'unknown', source: 'pdf_text', reviewStatus: 'pending_review', reviewReason: null,
    warnings: ['ocr_requires_expert_review'], sourceAnchors: [{ pageNumber: 1, bbox: [0.1, 0.2, 0.8, 0.35] }], ...overrides }
}
export function labJob(overrides: Partial<LabProcessingResponse> = {}): LabProcessingResponse {
  return { id: labJobId, labReportId, status: 'queued', createdAt: labTime, startedAt: null, completedAt: null, errorCode: null, ...overrides }
}
export function labVersion(overrides: Partial<LabReportVersionResponse> = {}): LabReportVersionResponse {
  return { id: labVersionId, labReportId, versionNumber: 1, createdAt: labTime, reason: 'document_uploaded', snapshot: { labName: 'Sentetik eski laboratuvar', collectedAt: null, collectedDate: '2026-11-29', results: [labResult({ rawValue: 'Eski sentetik sonuç', value: null, comparator: null })] }, ...overrides }
}
