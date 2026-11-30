import { createContext, useCallback, useContext, useEffect, useRef } from 'react'
import { useWorkspaceRead } from '../workspace/workspaceSession'

export const LabPanelScope = createContext<{ signal: AbortSignal; onFailure: (error: unknown) => boolean } | null>(null)
export function useLabScope() {
  const scope = useContext(LabPanelScope)
  if (!scope) throw new Error('A lab panel scope is required.')
  return scope
}
export function useLabRead<T>(load: (signal: AbortSignal) => Promise<T>) {
  const scope = useLabScope()
  const scopedLoad = useCallback((signal: AbortSignal) => load(AbortSignal.any([signal, scope.signal])), [load, scope.signal])
  return useWorkspaceRead(scopedLoad, scope.onFailure)
}
export function useLabRefresh(refresh: () => void) {
  const latest = useRef(refresh)
  useEffect(() => { latest.current = refresh }, [refresh])
  useEffect(() => {
    const visible = () => { if (document.visibilityState === 'visible') latest.current() }
    const timer = window.setInterval(visible, 30_000)
    window.addEventListener('focus', visible)
    return () => { window.clearInterval(timer); window.removeEventListener('focus', visible) }
  }, [])
}
