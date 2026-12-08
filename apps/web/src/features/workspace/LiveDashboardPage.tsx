import { useCallback, useEffect } from 'react'
import { Link } from 'react-router-dom'
import { Icon } from '../../core/components/Icon'
import { EmptyState } from '../../core/components/EmptyState'
import { getClients, getOverview, getRelationships } from '../relationships/relationshipApi'
import type { DietitianOverview } from '../relationships/relationshipApi'
import { useWorkspaceRead, useWorkspaceSession } from './workspaceSession'

import { defaultClientList, useClientListState } from '../relationships/clientListState'

const followUps: [keyof DietitianOverview, string, string][] = [
  ['noMealToday', 'Bugün öğün girmeyenler', 'ogunler'], ['overdueTasks', 'Görevi gecikenler', 'gorevler'],
  ['recentLabReports', 'Son 7 günde tahlil paylaşanlar', 'tahliller'], ['noActivePlan', 'Aktif programı olmayanlar', 'program'],
]

export function LiveDashboardPage() {
  const [, setList] = useClientListState()
  useEffect(() => { setList(defaultClientList()) }, [setList])
  const { dietitianId } = useWorkspaceSession()
  const loadClients = useCallback((signal: AbortSignal) => getClients(1, '', 'asc', signal), [])
  const loadRequests = useCallback((signal: AbortSignal) => getRelationships('pending', 1, dietitianId, signal), [dietitianId])
  const clients = useWorkspaceRead(loadClients)
  const requests = useWorkspaceRead(loadRequests)
  const overview = useWorkspaceRead(getOverview)
  return <>
    <div className="dashboard-heading"><div className="page-heading"><h1 tabIndex={-1}>Genel bakış</h1><p>Günlük çalışma alanınız. Her danışanla bir adım ileri.</p></div>
      <button className="button button-secondary" disabled={clients.pending || requests.pending || overview.pending} onClick={() => { clients.refresh(); requests.refresh(); overview.refresh() }}><Icon name="clock" />Özeti yenile</button>
    </div>
    <section className="card dashboard-quick-actions" aria-label="Günlük işlemler"><h2>Danışan takibini günlük iş akışınıza taşıyın.</h2><p>Programları, öğün kayıtlarını ve gelişimi aynı yerden takip edin.</p><div className="expert-pagination">
      <Link className="button button-primary" to="/calisma-alani/danisanlar"><Icon name="search" />Danışan ara ve görüntüle</Link>
      <Link className="button button-secondary" to="/calisma-alani/baglantilar">Bekleyen isteklere git</Link>
    </div></section>
    <section className="metrics-grid live-metrics" aria-label="Çalışma alanı özeti">
      <article className="metric-card"><div className="metric-top"><h2>Aktif danışanlar</h2><span className="metric-icon green"><Icon name="users" /></span></div>
        <strong className="metric-value">{clients.data?.totalCount ?? '—'}</strong><p>Aktif bağlantı kurduğunuz danışanlar</p>
      </article>
      <article className="metric-card" aria-labelledby="live-requests-title"><div className="metric-top"><h2 id="live-requests-title">Bekleyen istekler</h2><span className="metric-icon amber"><Icon name="link" /></span></div>
        <strong className="metric-value">{requests.data?.totalCount ?? '—'}</strong><p>Yanıtınızı bekleyen bağlantı talepleri</p>
        {requests.pending && <p role="status">Bekleyen istekler okunuyor…</p>}
        {requests.message && <><p role="alert" className="error-message">{requests.message}</p><button className="button button-secondary" onClick={requests.refresh}>İstekleri yeniden dene</button></>}
        {requests.data && <p>{requests.data.totalCount === 0 ? 'Bekleyen bağlantı talebi bulunmuyor.' : 'Talepleri Bağlantılar bölümünden yanıtlayabilirsiniz.'}</p>}
      </article>
    </section>
    <section className="card follow-up-overview" aria-labelledby="follow-up-title"><header className="card-header"><div><h2 id="follow-up-title">Takip listesi</h2><p>Her başlık yalnız o veriyi sizinle paylaşan danışanları sayar.</p></div></header>
      {overview.pending && <p className="panel-feedback" role="status">Takip listesi okunuyor…</p>}
      {overview.message && <div className="panel-feedback error-message" role="alert"><p>{overview.message}</p><button className="button button-secondary" onClick={overview.refresh}>Takip listesini yeniden dene</button></div>}
      {overview.data && <div className="follow-up-grid">{followUps.map(([key, label, section]) => { const group = overview.data![key]; return <article key={key} aria-label={label}>
        <h3>{label}</h3><strong className="metric-value">{group.count}</strong>
        {group.clients.length ? <ul>{group.clients.map(client => <li key={client.id}><Link to={`/calisma-alani/danisanlar/${client.id}?bolum=${section}`}>{client.displayName}</Link></li>)}</ul> : <p>Şu an bu durumda danışan yok.</p>}
        {group.count > group.clients.length && <small>ve {group.count - group.clients.length} danışan daha</small>}
      </article> })}</div>}
    </section>
    <div className="live-dashboard-columns"><div className="dashboard-primary">
      <section className="card" aria-labelledby="live-clients-title"><header className="card-header"><div><h2 id="live-clients-title">Danışanlarım</h2><p>Ad sırasına göre ilk danışanlarınız.</p></div><Link className="text-link" to="/calisma-alani/danisanlar">Tümünü gör<Icon name="arrow" /></Link></header>
        {clients.pending && <p role="status">Aktif danışanlar okunuyor…</p>}
        {clients.message && <><p role="alert" className="error-message">{clients.message}</p><button className="button button-secondary" onClick={clients.refresh}>Danışanları yeniden dene</button></>}
        {clients.data && (clients.data.totalCount === 0
          ? <EmptyState icon="users" title="İlk danışanınızla bağlantı kurun">Bağlantılar bölümünden davet kodu oluşturabilir ve gelen talepleri yanıtlayabilirsiniz.</EmptyState>
          : <ul className="live-client-list">{clients.data.items.slice(0, 5).map(client => <li key={client.id}><Link className="live-client-row" to={`/calisma-alani/danisanlar/${client.id}`}>
            <span className="client-avatar" aria-hidden="true">{client.displayName.slice(0, 1).toLocaleUpperCase('tr-TR')}</span><span className="client-identity"><strong>{client.displayName}</strong><small>Profili aç</small></span><Icon name="arrow" />
          </Link></li>)}</ul>)}
      </section>
    </div><aside className="card dashboard-workflow"><h2>Bugünün çalışma alanı</h2><Link to="/calisma-alani/ogun-incelemeleri"><Icon name="meal" /><span>Öğünleri incele<small>Kaydı aç, geri bildirim bırak.</small></span><Icon name="arrow" /></Link><Link to="/calisma-alani/programlar"><Icon name="plan" /><span>Programları aç<small>Danışana özel planla ve ata.</small></span><Icon name="arrow" /></Link><Link to="/calisma-alani/raporlar"><Icon name="chart" /><span>Gelişimi takip et<small>Paylaşılan ölçümler ve su kayıtları.</small></span><Icon name="arrow" /></Link><div className="inline-note"><Icon name="shield" /><p>Her bölüm, danışanın ilgili paylaşım izniyle açılır.</p></div></aside></div>
  </>
}
