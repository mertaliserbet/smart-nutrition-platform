import { afterEach, expect, test, vi } from 'vitest'
import { loadFoodCatalog } from './foodCatalogApi'

const row = (id: string, name: string, category: unknown) => ({
  id, name, sourceFoodId: name, servingBasisGrams: 100, caloriesKcal: 53, proteinGrams: 2.6, carbsGrams: 7.8, fatGrams: 1.5,
  category, isActive: true, portions: [{ sourcePortionId: 'kase', label: '1 kase', sourceAmount: 1, gramWeight: 250 }],
})

afterEach(() => vi.unstubAllGlobals())

test('icon category comes from the catalogue response and unknown categories fall back to the plain icon', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({
    items: [row('11111111-1111-4111-8111-111111111111', 'mercimek-corbasi', 'soups'), row('11111111-1111-4111-8111-111111111112', 'ayran', 'not-a-category')],
    totalCount: 2,
  }), { status: 200 })))
  const foods = await loadFoodCatalog()
  expect(foods.map(food => [food.name, food.category])).toEqual([['mercimek-corbasi', 'soups'], ['ayran', '']])
  expect(foods[0]!.portions).toEqual([{ id: 'kase', label: '1 kase', grams: 250 }])
})
