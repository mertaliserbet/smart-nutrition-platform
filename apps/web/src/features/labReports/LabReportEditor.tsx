import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { useWorkspaceSession } from '../workspace/workspaceSession'
import { patchLabReport, verifyLabReport, restartLabReview } from './labReportApi'
import type { LabReportSummaryResponse, LabResultResponse, LabResultChange, PatchLabReportRequest } from './labReportApi'
import { useLabMutation } from './useLabMutation'

import { emptyResult as empty, resultDraft as fromRow, resultValue as value, resultFields as fields } from './labResultDraft'
import { LabResultFields } from './LabResultFields'
import type { ResultDraft as Draft } from './labResultDraft'

type Edit = { base: number; row?: LabResultResponse; mode: 'metadata' | 'add' | 'update' | 'exclude' | 'restart'; originalMetadata: { labName: string; collectedAt: string; collectedDate: string }; metadata: { labName: string; collectedAt: string; collectedDate: string }; draft: Draft; original: Draft; reason: string }

export function LabReportEditor({ report, rows, clientId, reportId, refresh, busy, onVerified }: { report?: LabReportSummaryResponse; rows?: LabResultResponse[]; clientId: string; reportId: string; refresh: () => void; busy: boolean; onVerified?: (version: number) => void }) {
  const session = useWorkspaceSession(), mutation = useLabMutation(refresh)
  const form = useRef<HTMLFormElement>(null)
  const [edit, setEdit] = useState<Edit>(), [notice, setNotice] = useState('')
  useEffect(() => { form.current?.querySelector<HTMLElement>('input, select, textarea')?.focus() }, [edit?.mode, edit?.base, edit?.row?.id])
  function begin(mode: Edit['mode'], row?: LabResultResponse) {
    if (!report) return
    const metadata = { labName: report.labName ?? '', collectedAt: report.collectedAt ?? '', collectedDate: report.collectedDate ?? '' }, draft = row ? fromRow(row) : empty()
    setEdit({ base: report.versionNumber, mode, row, metadata, originalMetadata: metadata, draft, original: draft, reason: '' }); setNotice(''); mutation.setMessage('')
  }
  async function save(event: FormEvent) {
    event.preventDefault()
    if (!edit || !report || mutation.pending || edit.base !== report.versionNumber) return
    try {
      const input: PatchLabReportRequest = { expectedVersionNumber: edit.base, reason: edit.reason }
      if (!edit.reason.trim() || [...edit.reason].length > 2000) throw new Error('Değişiklik gerekçesi zorunludur ve en çok 2000 karakter olabilir.')
      if (edit.mode === 'restart') {
        await mutation.run(signal => restartLabReview(clientId, reportId, edit.base, edit.reason, session.token, signal), () => { setEdit(undefined); setNotice('Yeni inceleme sürümü oluşturuldu. Satırları yeniden inceleyip kendi sürümünüzü doğrulayın.') })
        return
      }
      for (const key of ['labName', 'collectedAt', 'collectedDate'] as const) if (edit.metadata[key] !== edit.originalMetadata[key]) input[key] = edit.metadata[key] || null
      if (edit.mode === 'exclude') {
        if (!edit.draft.reviewReason.trim()) throw new Error('Dışlama için inceleme gerekçesi yazın.')
        input.resultChanges = [{ operation: 'exclude', resultId: edit.row!.id, reviewReason: edit.draft.reviewReason }]
      } else if (edit.mode === 'add' || edit.mode === 'update') {
        const changes: Record<string, string | number | null> = {}
        for (const key of [...fields.map(([key]) => key), 'comparator', 'dateKind'] as const) {
          if (edit.mode === 'add' || edit.draft[key] !== edit.original[key]) changes[key] = value(key, edit.draft[key])
        }
        if (edit.mode === 'update') {
          if (edit.draft.reviewStatus !== edit.original.reviewStatus) changes.reviewStatus = edit.draft.reviewStatus
          if (edit.draft.reviewReason !== edit.original.reviewReason) changes.reviewReason = edit.draft.reviewReason || null
        }
        if (edit.mode === 'add' || Object.keys(changes).length) input.resultChanges = [{ ...changes, operation: edit.mode, ...(edit.row ? { resultId: edit.row.id } : {}) } as LabResultChange]
      }
      if (Object.keys(input).length === 2) throw new Error('Kaydedilecek değişiklik yok.')
      await mutation.run(signal => patchLabReport(clientId, reportId, input, session.token, signal), () => { setEdit(undefined); setNotice('Düzeltme kaydedildi. Doğrulama ayrı bir eylemdir.') })
    } catch (error) { mutation.setMessage(error instanceof Error ? error.message : 'Alanları kontrol edin.') }
  }
  const disabled = busy || mutation.pending || !report
  return <section className="lab-review-editor" aria-label="Uzman düzeltmesi ve doğrulaması">
    <h4>Düzeltme ve inceleme</h4>
    <p>Her satır için açık inceleme kararı verin. Kaydetme içerik sürümünü değiştirir; önceki doğrulama güncel sürüme taşınmaz.</p>
    {notice && <p role="status">{notice}</p>}{mutation.message && <p role="alert">{mutation.message}</p>}
    {!edit && <div className="lab-edit-actions"><button className="button button-secondary" disabled={disabled} onClick={() => begin('metadata')}>Rapor bilgilerini düzelt</button><button className="button button-secondary" disabled={disabled} onClick={() => begin('add')}>Satır ekle</button></div>}
    {!edit && rows && <ul className="lab-review-choices">{rows.map((row, index) => <li key={row.id}><span>{row.testName ?? `Satır ${index + 1}`} · {row.reviewStatus === 'pending_review' ? 'İnceleme bekliyor' : row.reviewStatus === 'accepted' ? 'Kabul edildi' : 'Dışlandı'}</span><button className="button button-secondary" disabled={disabled} onClick={() => begin('update', row)}>Düzelt / incele<span className="sr-only">: {row.testName ?? index + 1}</span></button><button className="button button-secondary" disabled={disabled} onClick={() => begin('exclude', row)}>Gerekçeli dışla<span className="sr-only">: {row.testName ?? index + 1}</span></button></li>)}</ul>}
    {edit && <form ref={form} onSubmit={event => { void save(event) }} className="lab-edit-form">
      <h5>{edit.mode === 'restart' ? 'Yeni inceleme sürümü' : edit.mode === 'metadata' ? 'Rapor bilgileri' : edit.mode === 'add' ? 'Yeni manuel satır' : edit.mode === 'exclude' ? 'Satırı dışla' : 'Satırı düzelt ve incele'} · taslak sürüm {edit.base}</h5>
      {edit.mode === 'restart' && <p>Gerekçeyle yeni sürüm oluşturulur; tüm sayfalardaki satır kararları inceleme bekliyor durumuna alınır. Önceki sürüm, doğrulama ve notlar korunur; yeni ilişkiye devredilmez.</p>}
      <p>Güncel sürüm: {report?.versionNumber ?? 'Okunuyor…'}. Boş bırakılan alan temizlenir. Gün ve açık saat dilimli zaman birlikte doldurulamaz.</p>
      {report && edit.base !== report.versionNumber && <p role="alert">Taslak eski sürüme ait. Alanlarınız korundu; güncel içerikle karşılaştırın. Yeni düzenleme için taslağı açıkça kapatın.</p>}
      <fieldset disabled={mutation.pending}><legend>{edit.mode === 'metadata' ? 'Rapor metadata' : 'Sonuç düzeltmesi'}</legend>
        {edit.mode === 'metadata' && <div className="lab-form-grid">{([['labName', 'Laboratuvar adı'], ['collectedDate', 'Örnek alma günü (YYYY-MM-DD)'], ['collectedAt', 'Örnek alma zamanı (açık saat dilimli)']] as const).map(([key, label]) => <label key={key}>{label}<input value={edit.metadata[key]} onChange={e => setEdit({ ...edit, metadata: { ...edit.metadata, [key]: e.target.value } })} /></label>)}</div>}
        {(edit.mode === 'add' || edit.mode === 'update') && <LabResultFields draft={edit.draft} onChange={draft => setEdit({ ...edit, draft })} />}
        {edit.mode === 'update' && <label>İnceleme kararı<select value={edit.draft.reviewStatus} onChange={e => setEdit({ ...edit, draft: { ...edit.draft, reviewStatus: e.target.value as Draft['reviewStatus'] } })}><option value="pending_review">İnceleme bekliyor</option><option value="accepted">Kabul et</option><option value="excluded">Dışla</option></select></label>}
        {(edit.mode === 'update' || edit.mode === 'exclude') && <label>İnceleme gerekçesi (uyarılı kabulde ve dışlamada zorunlu)<textarea value={edit.draft.reviewReason} onChange={e => setEdit({ ...edit, draft: { ...edit.draft, reviewReason: e.target.value } })} /></label>}
        <label>Değişiklik gerekçesi<textarea required value={edit.reason} onChange={e => setEdit({ ...edit, reason: e.target.value })} /></label>
      </fieldset>
      <div className="lab-edit-actions"><button type="submit" className="button button-primary" disabled={disabled || edit.base !== report?.versionNumber}>{mutation.pending ? 'Kaydediliyor…' : 'Düzeltmeyi kaydet'}</button><button type="button" className="button button-secondary" disabled={mutation.pending} onClick={() => { setEdit(undefined); mutation.setMessage('') }}>Taslağı kapat ve temizle</button></div>
    </form>}
    <div className="lab-edit-actions"><button className="button button-primary" disabled={disabled || !!edit} onClick={() => { if (report) void mutation.run(signal => verifyLabReport(reportId, report.versionNumber, session.dietitianId, session.token, signal), () => { onVerified?.(report.versionNumber); setNotice('Bu içerik sürümü doğrulandı.') }) }}>Güncel sürümü doğrula</button>
      <button className="button button-secondary" disabled={disabled || !!edit || !rows?.length} onClick={() => begin('restart')}>Yeni inceleme sürümü başlat</button></div>
    {report?.verificationStatus === 'verified' && <p>Mevcut doğrulama size ve bu ilişkiye aitse doğrulama eylemi aynı kanıtı kontrol eder. Önceki diyetisyenin doğrulamasında yeni inceleme sürümü başlatın; eski notlar aktarılmaz.</p>}
    <p>Tüm satırlar kabul edilmiş veya gerekçeyle dışlanmış, en az bir satır kabul edilmiş olmalıdır. Uyarılı kabul gerekçe gerektirir.</p>
    <p>Referans kuralları değiştiyse yeni inceleme sürümü başlatıp satırları yeniden inceleyin. Önceki sürümün sonuçları sessizce yeniden hesaplanmaz.</p>
  </section>
}
