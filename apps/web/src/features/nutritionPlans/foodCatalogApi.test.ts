import { afterEach, expect, test, vi } from 'vitest'
import { loadFoodCatalog, loadRetiredFoods, searchFoods } from './foodCatalogApi'

const row = (id: string, name: string, category: unknown) => ({
  id, name, sourceFoodId: name, servingBasisGrams: 100, caloriesKcal: 53, proteinGrams: 2.6, carbsGrams: 7.8, fatGrams: 1.5,
  category, isActive: true, portions: [{ sourcePortionId: 'kase', label: '1 kase', sourceAmount: 1, gramWeight: 250 }],
})

afterEach(() => vi.unstubAllGlobals())

test('an empty catalogue is asked for again', async () => {
  const request = vi.fn(async () => new Response(JSON.stringify({ items: [], totalCount: 0 }), { status: 200 }))
  vi.stubGlobal('fetch', request)
  expect(await loadFoodCatalog()).toEqual([])
  expect(await loadFoodCatalog()).toEqual([])
  expect(request).toHaveBeenCalledTimes(2)
})

test('search covers aliases, any word order and similar foods', () => {
  const food = (name: string, ...aliases: string[]) => ({ id: name, name, aliases, category: '', basisGrams: 100, portions: [], kcal: 1, protein: 1, carbs: 1, fat: 1 })
  const foods = [food('Tavuk göğsü', 'tavuk fileto'), food('Tavuk göğsü, haşlanmış', 'haşlanmış tavuk'), food('Izgara köfte', 'kasap köfte'), food('Elma')]
  const names = (query: string) => { const found = searchFoods(foods, query); return [found.similar, ...found.rows.map(row => row.name)] }
  expect(names(' ')).toEqual([false, ...foods.map(row => row.name)])
  expect(names('haşlanmış tavuk')).toEqual([false, 'Tavuk göğsü, haşlanmış'])
  expect(names('KASAP')).toEqual([false, 'Izgara köfte'])
  expect(names('ızgara tavuk göğsü')).toEqual([true, 'Tavuk göğsü', 'Tavuk göğsü, haşlanmış'])
  expect(names('turşu')).toEqual([false])
})

test('icon category comes from the catalogue response and unknown categories fall back to the plain icon', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({
    items: [row('11111111-1111-4111-8111-111111111111', 'mercimek-corbasi', 'soups'), row('11111111-1111-4111-8111-111111111112', 'ayran', 'not-a-category')],
    totalCount: 2,
  }), { status: 200 })))
  const foods = await loadFoodCatalog()
  expect(foods.map(food => [food.name, food.category])).toEqual([['mercimek-corbasi', 'soups'], ['ayran', '']])
  expect(foods[0]!.portions).toEqual([{ id: 'kase', label: '1 kase', grams: 250 }])
})

test('retired foods are read by id once, and an unreadable food is left out and asked again later', async () => {
  const known = '11111111-1111-4111-8111-111111111113', gone = '11111111-1111-4111-8111-111111111114'
  const request = vi.fn(async (url: string) => url.endsWith(known) ? new Response(JSON.stringify({ ...row(known, 'eski-pilav', null), isActive: false }), { status: 200 }) : new Response(null, { status: 404 }))
  vi.stubGlobal('fetch', request)
  expect((await loadRetiredFoods([known, gone])).map(food => food.name)).toEqual(['eski-pilav'])
  expect((await loadRetiredFoods([known, gone])).map(food => food.name)).toEqual(['eski-pilav'])
  expect(request.mock.calls.filter(([url]) => url === `/api/v1/food-items/${known}`)).toHaveLength(1)
  expect(request.mock.calls.filter(([url]) => url === `/api/v1/food-items/${gone}`)).toHaveLength(2)
})
