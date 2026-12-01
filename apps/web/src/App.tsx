import { lazy, Suspense, useEffect } from 'react'
import { Navigate, Route, Routes, useLocation } from 'react-router-dom'
import { AuthPage } from './features/auth/AuthPage'
import { PasswordResetPage } from './features/auth/PasswordResetPage'
import { EmailVerificationPage } from './features/auth/EmailVerificationPage'
import { AccountPage } from './features/auth/AccountPage'
import { ThemeProvider } from './core/theme/ThemeProvider'
import { AdminLoginPage } from './features/auth/AdminLoginPage'
import { DietitianApplicationPage } from './features/dietitians/DietitianApplicationPage'
import { DietitianStatusPage } from './features/dietitians/DietitianStatusPage'
import { MarketingPage } from './features/marketing/MarketingPage'

const AdminDietitiansPage = lazy(() => import('./features/dietitians/AdminDietitiansPage').then(module => ({ default: module.AdminDietitiansPage })))
const DietitianWorkspace = lazy(() => import('./features/workspace/DietitianWorkspace').then(module => ({ default: module.DietitianWorkspace })))

function RouteFocus() {
  const { pathname } = useLocation()
  useEffect(() => {
    let lastHeading: HTMLHeadingElement | null = null
    let lastTitle: string | null = null
    function updateHeading() {
      const heading = document.querySelector<HTMLHeadingElement>('h1')
      if (!heading || (heading === lastHeading && heading.textContent === lastTitle)) return
      lastHeading = heading; lastTitle = heading.textContent
      heading.focus()
      document.title = `${lastTitle} · Limely`
    }
    // Protected routes render their heading after the asynchronous session checks.
    const observer = new MutationObserver(updateHeading)
    observer.observe(document.getElementById('root') ?? document.body, { childList: true, subtree: true, characterData: true })
    updateHeading()
    return () => observer.disconnect()
  }, [pathname])
  return null
}

export default function App() {
  return (
    <ThemeProvider>
      <a className="skip-link" href="#main-content">İçeriğe geç</a>
      <Suspense fallback={<main id="main-content" className="not-found" aria-busy="true"><h1 tabIndex={-1}>Panel yükleniyor</h1><p role="status">Çalışma alanı hazırlanıyor…</p></main>}><Routes>
        <Route path="/" element={<Navigate to="/nasil-calisir" replace />} />
        <Route path="/nasil-calisir" element={<MarketingPage page="how" />} />
        <Route path="/ozellikler" element={<MarketingPage page="features" />} />
        <Route path="/diyetisyenler-icin" element={<MarketingPage page="dietitians" />} />
        <Route path="/giris" element={<AuthPage key="login" mode="login" />} />
        <Route path="/kayit" element={<Navigate to="/giris" replace />} />
        <Route path="/sifremi-unuttum" element={<PasswordResetPage />} />
        <Route path="/eposta-dogrulama" element={<EmailVerificationPage />} />
        <Route path="/hesabim" element={<AccountPage />} />
        <Route path="/uzman-basvurusu" element={<DietitianApplicationPage />} />
        <Route path="/uzman/basvuru-durumu" element={<DietitianStatusPage />} />
        <Route path="/yonetici-giris" element={<AdminLoginPage />} />
        <Route path="/yonetim" element={<Navigate to="/yonetim/uzmanlar" replace />} />
        <Route path="/yonetim/uzmanlar" element={<AdminDietitiansPage />} />
        <Route path="/calisma-alani/*" element={<DietitianWorkspace />} />
        <Route path="*" element={
          <main id="main-content" className="not-found">
            <p className="eyebrow">LIMELY</p>
            <h1 tabIndex={-1}>Bu sayfa bulunamadı.</h1>
            <p>Devam etmek için giriş ekranına dönebilirsiniz.</p>
            <a className="button button-primary" href="/giris">Giriş ekranına dön</a>
          </main>
        } />
      </Routes></Suspense>
      <RouteFocus />
    </ThemeProvider>
  )
}
