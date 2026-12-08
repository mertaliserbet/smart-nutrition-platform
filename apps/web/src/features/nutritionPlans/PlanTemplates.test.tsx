import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { WorkspaceContext } from '../workspace/workspaceSession'
import { NutritionPlanPanel } from './NutritionPlanPanel'
vi.mock('./foodCatalogApi', async importOriginal => ({ ...await importOriginal<typeof import('./foodCatalogApi')>(), loadFoodCatalog: () => Promise.resolve([]) }))

const client = '11111111-1111-4111-8111-111111111111', expert = '22222222-2222-4222-8222-222222222222'
const templateId = '99999999-9999-4999-8999-999999999999'
const session = { token: 'synthetic', dietitianId: expert, onFailure: vi.fn(() => false) }
const template = {
  id: templateId, title: 'Sentetik şablon', dailyCaloriesTargetKcal: 1800, dailyWaterTargetMl: null, carbsTargetPercent: null, proteinTargetPercent: null, fatTargetPercent: null,
  createdAt: '2026-12-08T10:00:00Z', updatedAt: '2026-12-08T10:00:00Z',
  items: [{ id: '77777777-7777-4777-8777-777777777771', nutritionPlanId: templateId, dayOfWeek: null, mealType: 'afternoon_snack', description: 'Sentetik yoğurt',
    recommendedQuantity: null, sortOrder: 0, recipeId: null, alternativeGroupId: null, foodItemId: null, foodPortionId: null, servings: null }],
}
function api() {
  return vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = String(input)
    if (path.startsWith('/api/v1/nutrition-plan-templates?')) return Response.json({ items: [template], totalCount: 1 })
    if (path === '/api/v1/nutrition-plan-templates' && init?.method === 'POST') return Response.json({ ...template, title: JSON.parse(String(init.body)).title }, { status: 201 })
    if (path === `/api/v1/nutrition-plan-templates/${templateId}` && init?.method === 'DELETE') return new Response(null, { status: 204 })
    return Response.json({ items: [], totalCount: 0 })
  })
}
function setup() {
  render(<WorkspaceContext.Provider value={session}><NutritionPlanPanel clientId={client} clientName="Hedef Sentetik Ada" /></WorkspaceContext.Provider>)
  return userEvent.setup()
}

describe('program templates', () => {
  it('opens a template as a dated-free draft with its title, targets and items', async () => {
    api(); const user = setup()
    await user.click(await screen.findByRole('button', { name: 'Şablondan oluştur' }))
    await user.click(await screen.findByRole('button', { name: 'Sentetik şablon şablonunu kullan' }))
    expect(screen.getByLabelText('Program başlığı')).toHaveValue('Sentetik şablon')
    expect(screen.getByText(/“Sentetik şablon” şablonu aktarıldı/)).toBeVisible()
    expect(screen.getAllByText('Sentetik yoğurt', { exact: false }).length).toBeGreaterThan(0)
  })
  it('saves the current draft as a template without dates', async () => {
    const request = api(); const user = setup()
    await user.click(await screen.findByRole('button', { name: 'Şablondan oluştur' }))
    await user.click(await screen.findByRole('button', { name: 'Sentetik şablon şablonunu kullan' }))
    await user.click(screen.getByRole('button', { name: 'Şablon olarak kaydet' }))
    expect(await screen.findByText(/Şablon kaydedildi/)).toBeVisible()
    const post = request.mock.calls.find(([path, init]) => path === '/api/v1/nutrition-plan-templates' && init?.method === 'POST')!
    const body = JSON.parse(String(post[1]!.body))
    expect(body).not.toHaveProperty('startDate'); expect(body).not.toHaveProperty('endDate')
    expect(body.items[0].mealType).toBe('afternoon_snack')
    expect(post[1]!.headers).toMatchObject({ 'X-CSRF-TOKEN': 'synthetic' })
  })
  it('deletes a template only after confirmation', async () => {
    const request = api(); const user = setup()
    await user.click(await screen.findByRole('button', { name: 'Şablondan oluştur' }))
    await user.click(await screen.findByRole('button', { name: 'Sentetik şablon şablonunu sil' }))
    expect(request.mock.calls.some(([, init]) => init?.method === 'DELETE')).toBe(false)
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Şablonu sil' }))
    await waitFor(() => expect(request.mock.calls.some(([path, init]) => path === `/api/v1/nutrition-plan-templates/${templateId}` && init?.method === 'DELETE')).toBe(true))
  })
})
