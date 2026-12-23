import { isUuid } from '../relationships/relationshipApi'
import { foodCategories } from './foodCategories'

export type FoodPortion = { id: string; label: string; grams: number }
export type CatalogFood = {
  id: string; name: string; category: string; basisGrams: number; portions: FoodPortion[]
  kcal: number | null; protein: number | null; carbs: number | null; fat: number | null
  aliases?: string[]
}
export type Nutrition = { kcal: number; protein: number; carbs: number; fat: number }

const nullable = (value: unknown) => value === null || (typeof value === 'number' && Number.isFinite(value) && value >= 0)
function food(value: unknown): CatalogFood | null {
  if (typeof value !== 'object' || value === null) return null
  const row = value as Record<string, unknown>
  if (!isUuid(row.id) || typeof row.name !== 'string' || typeof row.servingBasisGrams !== 'number' || row.servingBasisGrams <= 0 ||
    ![row.caloriesKcal, row.proteinGrams, row.carbsGrams, row.fatGrams].every(nullable) || !Array.isArray(row.portions)) return null
  const portions = row.portions.flatMap(item => {
    const portion = item as Record<string, unknown>
    return typeof portion?.sourcePortionId === 'string' && typeof portion.label === 'string' && typeof portion.gramWeight === 'number' && portion.gramWeight > 0
      ? [{ id: portion.sourcePortionId, label: portion.label.trim(), grams: portion.gramWeight }] : []
  })
  const category = typeof row.category === 'string' && foodCategories[row.category] ? row.category : ''
  const aliases = Array.isArray(row.aliases) ? row.aliases.filter(value => typeof value === 'string') : []
  return { id: row.id, name: row.name, aliases, category, basisGrams: row.servingBasisGrams, portions,
    kcal: row.caloriesKcal as number | null, protein: row.proteinGrams as number | null, carbs: row.carbsGrams as number | null, fat: row.fatGrams as number | null }
}

async function page(number: number, signal?: AbortSignal) {
  const response = await fetch(`/api/v1/food-items?page=${number}&pageSize=100`, { signal, credentials: 'same-origin', cache: 'no-store', redirect: 'error',
    headers: { 'X-Profile-Context': 'dietitian' } })
  if (response.status !== 200) throw new Error('Besin kataloğu yüklenemedi.')
  const body = await response.json() as { items?: unknown; totalCount?: unknown }
  if (!Array.isArray(body.items) || typeof body.totalCount !== 'number') throw new Error('Besin kataloğu doğrulanamadı.')
  return { items: body.items.flatMap(value => food(value) ?? []), total: body.totalCount }
}

let cache: Promise<CatalogFood[]> | undefined
// shortcut: the small project catalog is loaded whole and filtered in the browser; switch to the API's q search if it grows past a few thousand rows.
export function loadFoodCatalog() {
  cache ??= (async () => {
    const first = await page(1); const rest = Math.min(Math.ceil(first.total / 100), 20)
    const more = await Promise.all(Array.from({ length: Math.max(rest - 1, 0) }, (_, i) => page(i + 2)))
    return [first, ...more].flatMap(result => result.items)
  })()
  // A failed or still empty list is asked for again, so a catalog imported meanwhile appears without a page reload.
  cache.then(rows => { if (!rows.length) cache = undefined }, () => { cache = undefined })
  return cache
}

const retired = new Map<string, Promise<CatalogFood | null>>()
/** The catalog lists active foods only; older programs can link retired ones, which stay readable by id. Foods that cannot be read are left out. */
export async function loadRetiredFoods(ids: string[]) {
  const rows = await Promise.all(ids.map(id => {
    const known = retired.get(id)
    if (known) return known
    const request = (async () => {
      const response = await fetch(`/api/v1/food-items/${encodeURIComponent(id)}`, { credentials: 'same-origin', cache: 'no-store', redirect: 'error',
        headers: { 'X-Profile-Context': 'dietitian' } })
      return response.status === 200 ? food(await response.json()) : null
    })().catch(() => null)
    retired.set(id, request)
    void request.then(row => { if (!row) retired.delete(id) })
    return request
  }))
  return rows.filter(row => row !== null)
}

/** Grams of one serving: the chosen portion, else the catalog's own basis (100 g). */
export function servingGrams(item: CatalogFood, portion: string) {
  return item.portions.find(row => row.id === portion)?.grams ?? item.basisGrams
}
export function servingLabel(item: CatalogFood, portion: string) {
  const row = item.portions.find(value => value.id === portion)
  return row ? `${row.label} (${formatNumber(row.grams)} g)` : `${formatNumber(item.basisGrams)} g`
}
/** Prefer a household portion between 15 and 300 g; otherwise use the 100 g basis. */
export function defaultPortion(item: CatalogFood) {
  return item.portions.find(row => row.grams >= 15 && row.grams <= 300)?.id ?? ''
}
export function nutrition(item: CatalogFood, portion: string, servings: number): Nutrition {
  const factor = servingGrams(item, portion) / item.basisGrams * servings
  return { kcal: (item.kcal ?? 0) * factor, protein: (item.protein ?? 0) * factor, carbs: (item.carbs ?? 0) * factor, fat: (item.fat ?? 0) * factor }
}
export const targetTone = (value: number, target: number | null) => !target ? '' : Math.abs(value / target - 1) <= .1 ? 'is-on-target' : Math.abs(value / target - 1) <= .2 ? 'is-near-target' : 'is-off-target'
export const formatNumber = (value: number, digits = 1) => value.toLocaleString('tr-TR', { maximumFractionDigits: digits })
export const normalize = (value: string) => value.toLocaleLowerCase('tr-TR').normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/ı/g, 'i')

/** Finds foods by name or alias, in any word order. When none has every word, the closest ones are returned as similar. */
export function searchFoods(foods: CatalogFood[], query: string): { rows: CatalogFood[]; similar: boolean } {
  const words = normalize(query).split(/\s+/).filter(Boolean)
  if (!words.length) return { rows: foods, similar: false }
  const scored = foods.map(row => {
    const text = normalize([row.name, ...row.aliases ?? []].join(' | '))
    return { row, all: words.every(word => text.includes(word)), hits: words.filter(word => word.length > 2 && text.includes(word)).length }
  })
  const exact = scored.filter(value => value.all)
  if (exact.length) return { rows: exact.map(value => value.row), similar: false }
  const best = Math.max(0, ...scored.map(value => value.hits))
  return { rows: best ? scored.filter(value => value.hits === best).map(value => value.row) : [], similar: best > 0 }
}
