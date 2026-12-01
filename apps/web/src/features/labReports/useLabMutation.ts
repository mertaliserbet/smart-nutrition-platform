import { useEffect, useRef, useState } from 'react'
import { WebSessionError } from '../auth/webSessionApi'
import { useLabScope } from './labPanelScope'

export function useLabMutation(onRefresh: () => void) {
  const scope = useLabScope(), operation = useRef<AbortController | null>(null)
  const [pending, setPending] = useState(false), [message, setMessage] = useState('')
  useEffect(() => () => { operation.current?.abort() }, [])
  async function run(action: (signal: AbortSignal) => Promise<unknown>, success: () => void) {
    if (operation.current) return
    const controller = new AbortController(); operation.current = controller
    const signal = AbortSignal.any([controller.signal, scope.signal]); setPending(true); setMessage('')
    try {
      await action(signal); signal.throwIfAborted(); success(); onRefresh()
    } catch (error) {
      if (signal.aborted || scope.onFailure(error)) return
      if (error instanceof WebSessionError && error.status === 409) {
        setMessage('Sürüm çakışması: taslağınız korundu. Güncel sürüm yeniden okunuyor. Birleştirme veya otomatik gönderim yapılmadı.'); onRefresh()
      } else if (error instanceof WebSessionError && [400, 413, 422, 429].includes(error.status)) setMessage(error.message)
      else {
        setMessage('İşlemin sonucu doğrulanamadı. Otomatik tekrar gönderilmedi; taslağınız korundu. Yeniden göndermeden önce güncel kaydı ve not geçmişini kontrol edin.'); onRefresh()
      }
    } finally {
      if (operation.current === controller) operation.current = null
      if (!signal.aborted) setPending(false)
    }
  }
  return { pending, message, setMessage, run }
}
