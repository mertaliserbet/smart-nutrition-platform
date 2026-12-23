import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { WorkspaceContext } from '../workspace/workspaceSession'
import { NutritionPlanPanel } from './NutritionPlanPanel'
import type { NutritionPlanResponse } from './nutritionPlanApi'
vi.mock('./foodCatalogApi', async importOriginal => ({ ...await importOriginal<typeof import('./foodCatalogApi')>(), loadFoodCatalog: () => Promise.resolve([]) }))

const clientId = '17514097-4a19-4376-819e-045fe3180aae'
const dietitianId = '5b74318b-678d-4bf2-9b82-6a0b3d381376'
const planId = 'c428ae15-f14c-4685-a272-69a81225c9df'
const versionId = '02c808f1-e866-40c4-8b6f-082b66fda190'
const nextVersionId = '7aa0636c-cd80-4845-9f49-3100d8354496'
const itemId = 'e5a0eb64-90f3-495d-a426-f4ff9fa53ca6'
const row = (changes: Partial<NutritionPlanResponse> = {}): NutritionPlanResponse => ({
  id: planId, clientId, dietitianId, title: 'Sentetik program', startDate: '2026-10-29', endDate: null,
  dailyCaloriesTargetKcal: null, dailyWaterTargetMl: null, carbsTargetPercent: null, proteinTargetPercent: null, fatTargetPercent: null, status: 'draft', versionNumber: 1, versionId,
  createdAt: '2026-10-29T10:00:00Z', items: [{ id: itemId, nutritionPlanId: planId, dayOfWeek: null,
    mealType: 'breakfast', description: 'Sentetik öğün önerisi', recommendedQuantity: null, sortOrder: 0, recipeId: null, alternativeGroupId: null, foodItemId: null, foodPortionId: null, servings: null }], ...changes,
})
const list = (items: NutritionPlanResponse[] = []) => Response.json({ items, totalCount: items.length })
const metadata = { id: versionId, nutritionPlanId: planId, versionNumber: 1, createdAt: '2026-10-29T10:00:00Z' }
function setup() {
  const onFailure = vi.fn(() => false)
  const rendered = render(<WorkspaceContext.Provider value={{ token: 'synthetic-csrf', dietitianId, onFailure }}>
    <h2>Sentetik danışan kimliği</h2><NutritionPlanPanel clientId={clientId} />
  </WorkspaceContext.Provider>)
  return { ...rendered, user: userEvent.setup(), onFailure }
}
async function fill() {
  fireEvent.change(screen.getByLabelText('Program başlığı'), { target: { value: '  Sentetik program  ' } })
  fireEvent.change(screen.getByLabelText('Başlangıç tarihi'), { target: { value: '2026-10-29' } })
  fireEvent.click(screen.getByRole('button', { name: 'Öğün önerisi ekle' }))
  fireEvent.change(screen.getByLabelText('Öğün 1 açıklaması'), { target: { value: ' Sentetik öğün önerisi ' } })
}

describe('nutrition program workspace', () => {
  it('keeps basic identity but hides health content and editing when sharing is closed, and permits rechecking', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(new Response(null, { status: 403 })).mockResolvedValueOnce(list())
    const { user, onFailure } = setup()
    expect(await screen.findByRole('alert')).toHaveTextContent('izniniz bulunmuyor')
    expect(screen.getByText('Sentetik danışan kimliği')).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Yeni program oluştur' })).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Programları yeniden kontrol et' }))
    expect(await screen.findByRole('button', { name: 'Yeni program oluştur' })).toBeVisible()
    expect(onFailure).not.toHaveBeenCalled()
    expect(request.mock.calls[0]?.[0]).toBe(`/api/v1/nutrition-plans?clientId=${clientId}&page=1&pageSize=10`)
  })

  it('creates a draft with no guessed clinical targets or item identities, and never activates it implicitly', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list()).mockResolvedValueOnce(Response.json(row(), { status: 201 })).mockResolvedValueOnce(list([row()]))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Yeni program oluştur' }))
    expect(screen.getByLabelText('Günlük enerji hedefi (kcal, isteğe bağlı)')).toHaveValue('')
    await fill(); await user.click(screen.getByRole('button', { name: 'Taslak oluştur' }))
    expect(await screen.findByText('Taslak kaydedildi. Danışana atamak için programı etkinleştirin.')).toBeVisible()
    expect(request.mock.calls[1]?.[1]).toMatchObject({ method: 'POST', credentials: 'same-origin', cache: 'no-store', headers: { 'X-CSRF-TOKEN': 'synthetic-csrf' } })
    expect(JSON.parse(request.mock.calls[1]?.[1]?.body as string)).toEqual({ clientId, title: 'Sentetik program', startDate: '2026-10-29', endDate: null,
      dailyCaloriesTargetKcal: null, dailyWaterTargetMl: null, carbsTargetPercent: null, proteinTargetPercent: null, fatTargetPercent: null, items: [{ dayOfWeek: null, mealType: 'breakfast', description: 'Sentetik öğün önerisi', recommendedQuantity: null, sortOrder: 0, recipeId: null, alternativeGroupId: null, foodItemId: null, foodPortionId: null, servings: null }] })
    expect(request.mock.calls.some(([path]) => String(path).endsWith('/activate'))).toBe(false)
  })

  it('shows activation success only after the explicit bodyless CSRF request is confirmed', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list([row()])).mockResolvedValueOnce(Response.json(row({ status: 'active' }))).mockResolvedValueOnce(list([row({ status: 'active' })]))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Programı etkinleştir' }))
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Sentetik program')
    expect(request).toHaveBeenCalledTimes(1)
    await user.click(screen.getByRole('button', { name: 'Onayla ve etkinleştir' }))
    expect(await screen.findByText('Beslenme programı etkinleştirildi ve danışana atandı.')).toBeVisible()
    expect(request.mock.calls[1]?.[0]).toBe(`/api/v1/nutrition-plans/${planId}/activate`)
    expect(request.mock.calls[1]?.[1]).toMatchObject({ method: 'POST', headers: { 'X-CSRF-TOKEN': 'synthetic-csrf', 'X-Profile-Context': 'dietitian' } })
    expect(request.mock.calls[1]?.[1]?.body).toBeUndefined()
  })

  it('preserves the draft and gives no assigned success on a single-active conflict', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list([row()])).mockResolvedValueOnce(Response.json({ error: { code: 'active_nutrition_plan_conflict' } }, { status: 409 })).mockResolvedValueOnce(list([row()]))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Programı etkinleştir' }))
    expect(screen.getByRole('alertdialog')).toHaveTextContent('Sentetik program')
    expect(request).toHaveBeenCalledTimes(1)
    await user.click(screen.getByRole('button', { name: 'Onayla ve etkinleştir' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Başka bir aktif program var')
    expect(screen.getByText('Sürüm 1')).toHaveTextContent('TaslakSürüm 1')
    expect(screen.queryByText('Beslenme programı etkinleştirildi ve danışana atandı.')).not.toBeInTheDocument()
    await waitFor(() => expect(request).toHaveBeenCalledTimes(3))
  })

  const running = (changes: Partial<NutritionPlanResponse> = {}) => row({ id: nextVersionId, title: 'Eski program', status: 'active', items: row().items.map(item => ({ ...item, nutritionPlanId: nextVersionId })), ...changes })
  it.each([['on the same page', false], ['on another page', true]])('replaces the active program %s only after naming it in the confirmation', async (_name, paged) => {
    const request = vi.spyOn(globalThis, 'fetch').mockImplementation(async (path, options) => {
      if (options?.method === 'POST') return Response.json(row({ status: 'active' }))
      if (!paged) return list([row(), running()])
      return Response.json({ items: String(path).includes('&page=2&') ? [running()] : [row()], totalCount: 11 })
    })
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Programı etkinleştir' }))
    const dialog = await screen.findByRole('alertdialog')
    expect(dialog).toHaveTextContent('“Sentetik program” danışanın yeni programı olacak')
    expect(dialog).toHaveTextContent('“Eski program” arşivlenecek')
    expect(request.mock.calls.some(([, options]) => options?.method === 'POST')).toBe(false)
    await user.click(screen.getByRole('button', { name: 'Onayla ve değiştir' }))
    expect(await screen.findByText('Yeni program danışana atandı. “Eski program” arşivlendi.')).toBeVisible()
    const writes = request.mock.calls.filter(([, options]) => options?.method === 'POST')
    expect(writes.map(([path]) => path)).toEqual([`/api/v1/nutrition-plans/${planId}/activate?replacePlanId=${nextVersionId}`])
  })

  it('does not offer to replace an active program the dietitian does not own', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => list([row(), running({ dietitianId: null })]))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Programı etkinleştir' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('“Eski program” size ait değil')
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(request.mock.calls.some(([, options]) => options?.method === 'POST')).toBe(false)
  })

  it('shows personal and other dietitian programs read-only', async () => {
    const other = row({ id: nextVersionId, dietitianId: versionId, title: 'Başka uzman programı', items: row().items.map(item => ({ ...item, nutritionPlanId: nextVersionId })) })
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list([row({ dietitianId: null }), other]))
    setup()
    expect(await screen.findByText('Kişisel program · Salt okunur')).toBeVisible()
    expect(screen.getByText('Başka diyetisyenin programı · Salt okunur')).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Programı düzenle' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Programı etkinleştir' })).not.toBeInTheDocument()
    expect(screen.getAllByRole('button', { name: 'Sürüm geçmişini aç' })).toHaveLength(2)
  })

  it('patches only content and displays a newly confirmed version', async () => {
    const next = row({ title: 'Yeni sentetik başlık', versionNumber: 2, versionId: nextVersionId })
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list([row()])).mockResolvedValueOnce(Response.json(next)).mockResolvedValueOnce(list([next]))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Programı düzenle' }))
    fireEvent.change(screen.getByLabelText('Program başlığı'), { target: { value: next.title } })
    await user.click(screen.getByRole('button', { name: 'Yeni sürüm kaydet' }))
    expect(await screen.findByText('Sürüm 2')).toHaveTextContent('TaslakSürüm 2')
    expect(request.mock.calls[1]?.[0]).toBe(`/api/v1/nutrition-plans/${planId}`)
    expect(request.mock.calls[1]?.[1]?.method).toBe('PATCH')
    const body = JSON.parse(request.mock.calls[1]?.[1]?.body as string)
    expect(Object.keys(body).sort()).toEqual(['carbsTargetPercent', 'dailyCaloriesTargetKcal', 'dailyWaterTargetMl', 'endDate', 'fatTargetPercent', 'items', 'proteinTargetPercent', 'startDate', 'title'])
    expect(body.items[0]).not.toHaveProperty('id'); expect(body.items[0]).not.toHaveProperty('nutritionPlanId')
  })

  it('reads snapshots only under their parent program and offers no historical edit', async () => {
    const current = row(); const { title, startDate, endDate, dailyCaloriesTargetKcal, dailyWaterTargetMl, carbsTargetPercent, proteinTargetPercent, fatTargetPercent, items } = current
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list([current]))
      .mockResolvedValueOnce(Response.json({ items: [metadata], totalCount: 1 }))
      .mockResolvedValueOnce(Response.json({ ...metadata, snapshot: { title: 'Eski sentetik başlık', startDate, endDate, dailyCaloriesTargetKcal, dailyWaterTargetMl, carbsTargetPercent, proteinTargetPercent, fatTargetPercent, items } }))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Sürüm geçmişini aç' }))
    await user.click(await screen.findByRole('button', { name: 'Sürüm 1' }))
    const history = screen.getByRole('region', { name: 'Program sürüm geçmişi' })
    expect(await within(history).findByText('Sürüm 1: Eski sentetik başlık')).toBeVisible()
    expect(within(history).queryByRole('button', { name: /düzenle|kaydet/i })).not.toBeInTheDocument()
    expect(request.mock.calls[2]?.[0]).toBe(`/api/v1/nutrition-plans/${planId}/versions/${versionId}`)
    expect(screen.getByRole('heading', { name: title })).toBeVisible()
  })

  it('removes all program content and an open editor after sharing is revoked during a write', async () => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list([row()])).mockResolvedValueOnce(new Response(null, { status: 403 }))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Programı düzenle' }))
    await user.click(screen.getByRole('button', { name: 'Yeni sürüm kaydet' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('izniniz bulunmuyor')
    expect(screen.queryByText('Sentetik öğün önerisi')).not.toBeInTheDocument()
    expect(screen.queryByRole('form', { name: 'Beslenme programı formu' })).not.toBeInTheDocument()
    expect(screen.getByText('Sentetik danışan kimliği')).toBeVisible()
  })

  it('validates alternative groups in the same day and meal before sending them', async () => {
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list()).mockResolvedValueOnce(Response.json(row(), { status: 201 })).mockResolvedValueOnce(list([row()]))
    const { user } = setup()
    await user.click(await screen.findByRole('button', { name: 'Yeni program oluştur' })); await fill()
    await user.selectOptions(screen.getByLabelText('Öğün 1 alternatif grubu'), 'new')
    const alternativeGroup = screen.getByLabelText<HTMLSelectElement>('Öğün 1 alternatif grubu').value
    await user.click(screen.getByRole('button', { name: 'Taslak oluştur' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('en az iki öneri')
    expect(request).toHaveBeenCalledTimes(1)
    await user.click(screen.getByRole('button', { name: 'Öğün önerisi ekle' }))
    fireEvent.change(screen.getByLabelText('Öğün 2 açıklaması'), { target: { value: 'Sentetik alternatif' } })
    await user.selectOptions(screen.getByLabelText('Öğün 2 alternatif grubu'), alternativeGroup)
    await user.selectOptions(screen.getByLabelText('Öğün 2 günü'), '1')
    await user.click(screen.getByRole('button', { name: 'Taslak oluştur' }))
    expect(request).toHaveBeenCalledTimes(1)
    await user.click(screen.getByRole('button', { name: 'Sentetik alternatif önerisini düzenle' }))
    await user.selectOptions(screen.getByLabelText('Öğün 2 günü'), '')
    await user.click(screen.getByRole('button', { name: 'Taslak oluştur' }))
    await screen.findByText('Taslak kaydedildi. Danışana atamak için programı etkinleştirin.')
    const body = JSON.parse(request.mock.calls[1]?.[1]?.body as string)
    expect(body.items[0].alternativeGroupId).toBe(body.items[1].alternativeGroupId)
    expect(body.items.map((item: { sortOrder: number }) => item.sortOrder)).toEqual([0, 1])
  })

  it.each([
    { ...row(), clientId: versionId },
    { ...row(), startDate: '2026-02-30' },
    { ...row(), items: [{ ...row().items[0]!, nutritionPlanId: versionId }] },
  ])('rejects mismatched ownership and malformed server content before rendering health data', async invalid => {
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list([invalid]))
    setup()
    expect(await screen.findByRole('alert')).toHaveTextContent('Program yanıtı doğrulanamadı')
    expect(screen.queryByText('Sentetik öğün önerisi')).not.toBeInTheDocument()
  })

  it('blocks duplicate submissions, aborts a pending write on unmount and never automatically retries', async () => {
    let finish!: (response: Response) => void
    const request = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(list()).mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
    const { user, unmount } = setup()
    await user.click(await screen.findByRole('button', { name: 'Yeni program oluştur' })); await fill()
    const form = screen.getByRole('form', { name: 'Beslenme programı formu' })
    fireEvent.submit(form); fireEvent.submit(form)
    expect(request).toHaveBeenCalledTimes(2)
    expect(screen.getByRole('button', { name: 'Kaydediliyor…' })).toBeDisabled()
    const signal = request.mock.calls[1]?.[1]?.signal
    unmount(); expect(signal?.aborted).toBe(true)
    await act(async () => finish(Response.json(row(), { status: 201 })))
    expect(request).toHaveBeenCalledTimes(2)
  })
})
