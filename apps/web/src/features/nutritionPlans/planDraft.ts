import type { MealType, NutritionPlanResponse, NutritionPlanSnapshot, NutritionPlanTemplate, PlanContentRequest } from './nutritionPlanApi'

export const planDays = ['Her gün', 'Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma', 'Cumartesi', 'Pazar']
export type ItemForm = { key: string; day: string; meal: MealType; description: string; quantity: string; group: string; food: string; portion: string; servings: number }
export type PlanDraft = { title: string; start: string; end: string; calories: string; water: string; carbs: string; protein: string; fat: string; items: ItemForm[] }
export const blankItem = (day = ''): ItemForm => ({ key: crypto.randomUUID(), day, meal: 'breakfast', description: '', quantity: '', group: '', food: '', portion: '', servings: 0 })
export function planDraft(initial?: Omit<NutritionPlanSnapshot, 'startDate' | 'endDate'> & { startDate?: string; endDate?: string | null }): PlanDraft {
  return { title: initial?.title ?? '', start: initial?.startDate ?? '', end: initial?.endDate ?? '',
    calories: initial?.dailyCaloriesTargetKcal?.toString() ?? '', water: initial?.dailyWaterTargetMl?.toString() ?? '',
    carbs: initial?.carbsTargetPercent?.toString() ?? '', protein: initial?.proteinTargetPercent?.toString() ?? '', fat: initial?.fatTargetPercent?.toString() ?? '',
    items: initial?.items.map(item => ({ key: item.id, day: item.dayOfWeek?.toString() ?? '', meal: item.mealType,
      description: item.description, quantity: item.recommendedQuantity ?? '', group: item.alternativeGroupId ?? '',
      food: item.foodItemId ?? '', portion: item.foodPortionId ?? '', servings: item.servings ?? 0 })) ?? [] }
}
export function copyItems(items: ItemForm[], day?: string): ItemForm[] {
  const groups = new Map<string, string>()
  return items.map(item => {
    if (item.group && !groups.has(item.group)) groups.set(item.group, crypto.randomUUID())
    return { ...item, key: crypto.randomUUID(), day: day ?? item.day, group: item.group ? groups.get(item.group)! : '' }
  })
}
export function reusablePlanDraft(source: NutritionPlanResponse): PlanDraft {
  return { ...planDraft(), items: copyItems(planDraft(source).items) }
}
// Title and targets come along; dates are always chosen for the new client.
export function templateDraft(template: NutritionPlanTemplate): PlanDraft {
  const draft = planDraft(template)
  return { ...draft, items: copyItems(draft.items) }
}
export function draftSignature(draft: PlanDraft) {
  return JSON.stringify({ ...draft, items: draft.items.map(({ key: _key, ...item }) => item) })
}
const validDate = (input: string) => /^\d{4}-\d{2}-\d{2}$/.test(input) && input.slice(0, 4) !== '0000' &&
  Number.isFinite(Date.parse(`${input}T00:00:00Z`)) && new Date(`${input}T00:00:00Z`).toISOString().slice(0, 10) === input
const target = (input: string) => input.trim() === '' ? null : /^\d+(?:[.,]\d+)?$/.test(input.trim()) ? Number(input.trim().replace(',', '.')) : NaN
export function validateDraft(draft: PlanDraft): Record<string, string> {
  const errors: Record<string, string> = {}
  if (!draft.title.trim()) errors['plan-title'] = 'Program adını yazın.'
  else if (Array.from(draft.title.trim()).length > 120) errors['plan-title'] = 'Program adı en fazla 120 karakter olabilir.'
  if (!validDate(draft.start)) errors['plan-start'] = 'Başlangıç tarihini seçin.'
  if (draft.end && !validDate(draft.end)) errors['plan-end'] = 'Geçerli bir bitiş tarihi seçin.'
  else if (draft.end && draft.end < draft.start) errors['plan-end'] = 'Bitiş tarihi başlangıç tarihinden önce olamaz.'
  for (const [id, value] of [['plan-kcal', target(draft.calories)], ['plan-water', target(draft.water)]] as const)
    if (value !== null && (!Number.isFinite(value) || value <= 0)) errors[id] = 'Sıfırdan büyük bir sayı yazın ya da boş bırakın.'
  const macros = [draft.carbs, draft.protein, draft.fat].map(value => value.trim())
  if (macros.some(Boolean) && (!macros.every(value => /^\d{1,3}$/.test(value)) || macros.reduce((sum, value) => sum + Number(value), 0) !== 100))
    errors['plan-carbs'] = 'Üç yüzdeyi de toplamı 100 olacak şekilde tam sayı yazın ya da hepsini boş bırakın.'
  if (draft.items.length < 1) errors['plan-add-item'] = 'Programa en az bir öğün önerisi ekleyin.'
  else if (draft.items.length > 100) errors['plan-add-item'] = 'Bir programda en fazla 100 öğün önerisi olabilir.'
  for (const item of draft.items) {
    if (!item.description.trim()) errors[`description-${item.key}`] = 'Öğün açıklamasını yazın.'
    else if (Array.from(item.description.trim()).length > 2000) errors[`description-${item.key}`] = 'Açıklama en fazla 2000 karakter olabilir.'
    if (Array.from(item.quantity.trim()).length > 200) errors[`quantity-${item.key}`] = 'Miktar en fazla 200 karakter olabilir.'
    if (item.group) {
      const members = draft.items.filter(row => row.group === item.group)
      if (members.length < 2 || members.some(row => row.day !== item.day || row.meal !== item.meal))
        errors[`group-${item.key}`] = 'Alternatif grubuna aynı gün ve öğünden en az iki öneri ekleyin.'
    }
  }
  return errors
}
export function draftContent(draft: PlanDraft): PlanContentRequest {
  return { title: draft.title.trim(), startDate: draft.start, endDate: draft.end || null,
    dailyCaloriesTargetKcal: target(draft.calories), dailyWaterTargetMl: target(draft.water),
    ...macroTargets(draft),
    items: draft.items.map((item, index) => ({ dayOfWeek: item.day ? Number(item.day) : null, mealType: item.meal,
      description: item.description.trim(), recommendedQuantity: item.quantity.trim() || null, sortOrder: index, recipeId: null, alternativeGroupId: item.group || null,
      foodItemId: item.food || null, foodPortionId: item.food ? item.portion || null : null, servings: item.food ? item.servings : null })) }
}
function macroTargets(draft: PlanDraft) {
  const empty = ![draft.carbs, draft.protein, draft.fat].some(value => value.trim())
  return { carbsTargetPercent: empty ? null : Number(draft.carbs), proteinTargetPercent: empty ? null : Number(draft.protein), fatTargetPercent: empty ? null : Number(draft.fat) }
}
