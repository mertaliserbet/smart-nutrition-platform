import type { LabResultInput, LabResultResponse } from './labReport.types'

export const resultFields = [
  ['testName', 'Test adı'], ['testCode', 'Test kodu'], ['rawValue', 'Ham sonuç'], ['value', 'Sayısal değer'],
  ['unit', 'Birim'], ['rawReference', 'Ham referans'], ['referenceLow', 'Referans alt sınır'], ['referenceHigh', 'Referans üst sınır'],
  ['sourceFlag', 'Kaynak işareti'], ['sourceDate', 'Kaynak günü (YYYY-MM-DD)'], ['sourceAt', 'Kaynak zamanı (açık saat dilimli)'], ['dateRaw', 'Ham tarih'],
] as const
export type ResultDraft = Record<keyof LabResultInput, string> & { reviewStatus: LabResultResponse['reviewStatus']; reviewReason: string }
export const emptyResult = (): ResultDraft => ({ testName: '', testCode: '', rawValue: '', value: '', comparator: '', unit: '', rawReference: '', referenceLow: '', referenceHigh: '', sourceFlag: '', sourceDate: '', sourceAt: '', dateRaw: '', dateKind: 'unknown', reviewStatus: 'pending_review', reviewReason: '' })
export function resultDraft(row: LabResultResponse): ResultDraft {
  const draft = emptyResult()
  for (const [key] of resultFields) draft[key] = row[key] === null ? '' : String(row[key])
  return { ...draft, comparator: row.comparator ?? '', dateKind: row.dateKind, reviewStatus: row.reviewStatus, reviewReason: row.reviewReason ?? '' }
}
export function resultValue(key: string, text: string): string | number | null {
  if (text === '') return null
  if (!['value', 'referenceLow', 'referenceHigh'].includes(key)) return text
  if (!/^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$/.test(text) || !Number.isFinite(Number(text))) throw new Error('Sayısal alanlara noktalı, sonlu sayı yazın; nitel veya eşitsizlikli sonucu ham sonuç alanında koruyun.')
  const normalize = (s: string) => {
    const [mantissa = '', exp = '0'] = s.toLowerCase().split('e'), [whole = '', fraction = ''] = mantissa.split('.')
    let digits = (whole.replace('-', '') + fraction).replace(/^0+/, ''), scale = fraction.length - Number(exp)
    while (digits.endsWith('0')) { digits = digits.slice(0, -1); scale-- }
    return digits ? `${s.startsWith('-') ? '-' : ''}${digits}:${scale}` : '0'
  }
  if (normalize(text) !== normalize(String(Number(text)))) throw new Error('Sayısal değer bu formda kayıpsız gösterilemiyor. Özgün sonucu ham sonuç alanında koruyun.')
  return Number(text)
}
export function resultInput(draft: ResultDraft): LabResultInput {
  return Object.fromEntries([...resultFields.map(([key]) => key), 'comparator', 'dateKind'].map(key => [key, resultValue(key, draft[key as keyof ResultDraft])])) as LabResultInput
}
