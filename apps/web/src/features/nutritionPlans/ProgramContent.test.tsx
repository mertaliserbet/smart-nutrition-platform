import { render, screen } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import type { NutritionPlanItem, NutritionPlanSnapshot } from './nutritionPlanApi'
import { ProgramContent } from './ProgramContent'

// Synthetic values only.
const active = '88888888-8888-4888-8888-888888888891', retired = '88888888-8888-4888-8888-888888888892'
const food = (id: string, name: string, caloriesKcal: number, isActive: boolean) => ({ id, name, servingBasisGrams: 100, caloriesKcal, proteinGrams: 1, carbsGrams: 1, fatGrams: 1, category: null, isActive, portions: [] })
const item = (sortOrder: number, description: string, foodItemId: string): NutritionPlanItem => ({
  id: `77777777-7777-4777-8777-77777777778${sortOrder}`, nutritionPlanId: '44444444-4444-4444-8444-444444444444', dayOfWeek: 1, mealType: 'lunch', description,
  recommendedQuantity: '1 porsiyon', sortOrder, recipeId: null, alternativeGroupId: null, foodItemId, foodPortionId: null, servings: 1,
})
afterEach(() => { vi.restoreAllMocks() })

it('adds the kcal of a food that has left the active catalog to the meal and day totals', async () => {
  vi.spyOn(globalThis, 'fetch').mockImplementation(async url => String(url).endsWith(retired) ? Response.json(food(retired, 'Eski pilav', 130, false))
    : Response.json({ items: [food(active, 'Ayran', 40, true)], totalCount: 1 }))
  const value: NutritionPlanSnapshot = { title: 'Eski program', startDate: '2026-11-18', endDate: null, dailyCaloriesTargetKcal: null, dailyWaterTargetMl: null,
    carbsTargetPercent: null, proteinTargetPercent: null, fatTargetPercent: null, items: [item(0, 'Ayran', active), item(1, 'Eski pilav', retired)] }
  render(<ProgramContent value={value} />)
  expect(await screen.findByText('130 kcal')).toBeVisible()
  expect(screen.getAllByText('170 kcal')).toHaveLength(2)
})
