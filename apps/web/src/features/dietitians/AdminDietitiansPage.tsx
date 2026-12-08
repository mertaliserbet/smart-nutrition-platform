import { Select } from '../../core/components/Select'
import { useEffect, useRef, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { WorkspaceLayout } from '../workspace/WorkspaceLayout'
import { EmptyState } from '../../core/components/EmptyState'
import { Icon } from '../../core/components/Icon'
import { Pager } from '../../core/components/Pager'
import { getAccount, getCsrf, WebSessionError } from '../auth/webSessionApi'
import { listApplications, rejectDietitian, verifyDietitian } from './dietitianApi'
import type { DietitianReviewItem } from './dietitianApi'
import './dietitians.css'

export function AdminDietitiansPage() {
  const [items, setItems] = useState<DietitianReviewItem[]>([])
  const [total, setTotal] = useState<number>()
  const [page, setPage] = useState(1)
  const [verified, setVerified] = useState(false)
  const [profile, setProfile] = useState<{ displayName: string; email: string; token: string }>()
  const [pending, setPending] = useState(false)
  const [message, setMessage] = useState('')
  const [notice, setNotice] = useState('')
  const [rejecting, setRejecting] = useState<{ id: string; reason: string }>()
  const operation = useRef<AbortController | null>(null)
  const csrf = useRef<string | null>(null)
  const navigate = useNavigate()

  function failed(error: unknown) {
    if (error instanceof WebSessionError && [400, 401, 403].includes(error.status)) {
      csrf.current = null; setItems([]); setTotal(undefined); setProfile(undefined)
    }
    if (error instanceof WebSessionError && error.status === 401) navigate('/yonetici-giris', { replace: true })
    else setMessage(error instanceof WebSessionError ? error.message : 'İşlem doğrulanamadı. Yeniden kontrol edin.')
  }

  async function load(targetPage = page, targetVerified = verified) {
    if (operation.current) return
    const controller = new AbortController(); operation.current = controller
    setItems([]); setTotal(undefined); csrf.current = null; setMessage(''); setNotice(''); setPending(true)
    setVerified(targetVerified); setPage(targetPage)
    try {
      const token = await getCsrf(controller.signal)
      const account = await getAccount(controller.signal)
      if (account.role !== 'admin') throw new WebSessionError(403, 'Bu alan yalnız MFA ile giriş yapan yöneticiler içindir.')
      const result = await listApplications(targetPage, controller.signal, targetVerified)
      if (!controller.signal.aborted) { csrf.current = token; setItems(result.items); setTotal(result.totalCount); setProfile({ token, displayName: account.displayName ?? 'Yönetici', email: account.email }) }
    } catch (error) { if (!controller.signal.aborted) failed(error) }
    finally { if (!controller.signal.aborted) { operation.current = null; setPending(false) } }
  }

  useEffect(() => {
    void load(1)
    return () => { operation.current?.abort(); operation.current = null; csrf.current = null }
    // No automatic polling or mutation retry across account/session changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  async function decide(id: string, reason?: string) {
    if (operation.current || !csrf.current) return
    const controller = new AbortController(); operation.current = controller
    setMessage(''); setNotice(''); setPending(true)
    try {
      const result = reason === undefined ? await verifyDietitian(id, csrf.current, controller.signal) : await rejectDietitian(id, reason, csrf.current, controller.signal)
      if (!controller.signal.aborted) {
        setItems(current => current.filter(row => row.id !== result.id)); setTotal(current => current === undefined ? undefined : Math.max(0, current - 1))
        setRejecting(undefined)
        setNotice(reason === undefined ? `${result.displayName} için uzman onayı kaydedildi.` : `${result.displayName} başvurusu reddedildi.`)
      }
    } catch (error) { if (!controller.signal.aborted) failed(error) }
    finally { if (!controller.signal.aborted) { operation.current = null; setPending(false) } }
  }

  return <WorkspaceLayout audience="admin" profile={profile}>
    <div className="page-heading"><p className="eyebrow">YÖNETİM ÇALIŞMA ALANI</p><h1 tabIndex={-1}>Uzman başvuruları</h1><p>Mesleki kayıt açıklamalarını inceleyin ve diyetisyen doğrulamalarını yönetin.</p></div>
    <div className="inline-note"><Icon name="shield" /><p>Uzman onayı yalnız mesleki profili doğrular. Danışan sağlık verilerine erişim sağlamaz.</p></div>
    {pending && <p role="status">İşlem sürüyor…</p>}
    {message && <p className="form-message error-message" role="alert">{message}</p>}
    {notice && <p className="form-message" role="status">{notice}</p>}
    <section className="card admin-review-card"><header className="card-header"><div><h2>{verified ? 'Onaylı diyetisyenler' : 'İnceleme bekleyen başvurular'}</h2>
      <p>{total === undefined ? 'Başvurular kontrol ediliyor' : verified ? `Onaylı diyetisyen: ${total}` : `İnceleme bekleyen başvuru: ${total}`}</p>
      {!verified && <p className="admin-review-note">Onay öncesinde uzmanın e-posta doğrulamasını tamamlaması gerekir.</p>}</div>
      <label className="panel-filter">Başvuru durumu<Select value={String(verified)} disabled={pending} onChange={event => { void load(1, event.target.value === 'true') }}><option value="false">Onay bekleyen</option><option value="true">Onaylı</option></Select></label>
      <button className="button button-secondary pager-refresh" aria-label="Başvuruları yeniden kontrol et" disabled={pending} onClick={() => { void load() }}><Icon name="refresh" />Yenile</button>
    </header>
    {!pending && total === 0 && <EmptyState icon="shield" title={verified ? 'Onaylı diyetisyen bulunmuyor.' : 'İnceleme bekleyen başvuru bulunmuyor.'}>Başvuruları yenileyerek güncel listeyi kontrol edebilirsiniz.</EmptyState>}
    <ul className="expert-review-list admin-review-list" aria-label={verified ? 'Onaylı diyetisyenler' : 'Bekleyen uzman başvuruları'}>
      {items.map(row => <li key={row.id}><div className="connection-heading"><h2>{row.displayName}</h2><span className={row.isVerified ? 'access-badge' : 'neutral-badge'}>{row.isVerified ? 'Onaylı' : 'Onay bekliyor'}</span></div><p className="eyebrow license-label">MESLEKİ KAYIT AÇIKLAMASI</p><p className="expert-license">{row.licenseInfo}</p>
        {!row.isVerified && rejecting?.id !== row.id && <div className="admin-review-actions"><button className="button button-primary" disabled={pending || !csrf.current} onClick={() => { void decide(row.id) }} aria-label={`${row.displayName} için uzman onayı ver`}>Uzmanı onayla<Icon name="check" /></button>
          <button className="button button-secondary" disabled={pending || !csrf.current} onClick={() => setRejecting({ id: row.id, reason: '' })} aria-label={`${row.displayName} başvurusunu reddet`}>Reddet</button></div>}
        {rejecting?.id === row.id && <form className="admin-reject-form" aria-label={`${row.displayName} başvurusunu reddet`} onSubmit={event => { event.preventDefault(); void decide(row.id, rejecting.reason.trim()) }}>
          <label>Ret gerekçesi<small>Başvuru sahibine gösterilir.</small><textarea value={rejecting.reason} maxLength={1000} required rows={3} onChange={event => setRejecting({ id: row.id, reason: event.target.value })} /></label>
          <div className="admin-review-actions"><button className="button button-primary" disabled={pending || !rejecting.reason.trim()}>Reddi kaydet</button><button className="button button-secondary" type="button" disabled={pending} onClick={() => setRejecting(undefined)}>Vazgeç</button></div>
        </form>}
      </li>)}
    </ul>
    <Pager className="admin-review-pager" status={`Sayfa ${page}`} previousLabel="Önceki sayfa" nextLabel="Sonraki sayfa" previousDisabled={pending || page <= 1}
      nextDisabled={pending || total === undefined || page * 10 >= total} onPrevious={() => { void load(page - 1) }} onNext={() => { void load(page + 1) }} />
    </section>
    {message && !profile && <Link className="text-link" to="/yonetici-giris">Yönetici girişine dön</Link>}
  </WorkspaceLayout>
}
