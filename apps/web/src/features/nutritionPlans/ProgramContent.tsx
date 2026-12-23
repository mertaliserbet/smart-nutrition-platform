import { useEffect, useState } from 'react'
import { Icon } from '../../core/components/Icon'
import { mealLabels } from './nutritionPlanApi'
import type { MealType, NutritionPlanItem, NutritionPlanSnapshot } from './nutritionPlanApi'
import { formatNumber, loadFoodCatalog, loadRetiredFoods, nutrition, targetTone } from './foodCatalogApi'
import type { CatalogFood } from './foodCatalogApi'
import { FoodIcon } from './FoodIcon'

const dayLabels = ['Her gün', 'Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma', 'Cumartesi', 'Pazar']
const mealOrder = Object.keys(mealLabels) as MealType[]
const shortDate = (value: string, year: boolean) => new Date(`${value}T00:00:00`).toLocaleDateString('tr-TR', { day: 'numeric', month: 'short', ...(year ? { year: 'numeric' } : {}) })

function useFoods(linked: string[]) {
  const ids = [...new Set(linked)].sort().join()
  const [foods, setFoods] = useState<Map<string, CatalogFood>>()
  useEffect(() => {
    if (!ids) return
    let live = true
    // Icons and kcal are extras: without the catalog the rows still show name and quantity.
    void (async () => {
      const catalog = await loadFoodCatalog()
      const active = new Set(catalog.map(row => row.id))
      const rows = [...catalog, ...await loadRetiredFoods(ids.split(',').filter(id => !active.has(id)))]
      if (live) setFoods(new Map(rows.map(row => [row.id, row])))
    })().catch(() => undefined)
    return () => { live = false }
  }, [ids])
  return foods
}

/** Alternatives of one group stay next to each other, in the order the first one appears. */
function ordered(items: NutritionPlanItem[]) {
  const seen = new Set<string>()
  return items.flatMap(item => {
    if (!item.alternativeGroupId) return [item]
    if (seen.has(item.alternativeGroupId)) return []
    seen.add(item.alternativeGroupId)
    return items.filter(row => row.alternativeGroupId === item.alternativeGroupId)
  })
}

export function ProgramContent({ value }: { value: NutritionPlanSnapshot }) {
  const foods = useFoods(value.items.flatMap(item => item.foodItemId ? [item.foodItemId] : []))
  const groups = [...new Set(value.items.flatMap(row => row.alternativeGroupId ? [row.alternativeGroupId] : []))]
  const days = [...new Set(value.items.flatMap(row => row.dayOfWeek === null ? [] : [row.dayOfWeek]))].sort((a, b) => a - b)
  const [picked, setPicked] = useState(days[0] ?? 0)
  const day = days.includes(picked) ? picked : days[0] ?? 0
  const dayItems = value.items.filter(row => row.dayOfWeek === null || row.dayOfWeek === day)
  const kcal = (item: NutritionPlanItem) => {
    const food = item.foodItemId ? foods?.get(item.foodItemId) : undefined
    return food && food.kcal !== null && item.servings !== null ? nutrition(food, item.foodPortionId ?? '', item.servings).kcal : null
  }
  // A group is one choice: only its first suggestion counts toward the totals.
  const counted = (rows: NutritionPlanItem[]) => rows.filter((row, i) => !row.alternativeGroupId || rows.findIndex(other => other.alternativeGroupId === row.alternativeGroupId) === i)
  const total = (rows: NutritionPlanItem[]) => { const values = counted(rows).map(kcal).filter(item => item !== null); return values.length ? values.reduce((sum, item) => sum + item, 0) : null }
  const dayTotal = total(dayItems)
  const target = value.dailyCaloriesTargetKcal
  const macros = [['K', value.carbsTargetPercent], ['P', value.proteinTargetPercent], ['Y', value.fatTargetPercent]] as const
  return <div className="nutrition-content program-view">
    <dl className="program-view-summary">
      <div><dt><Icon name="calendar" />Tarih aralığı</dt><dd><span><time dateTime={value.startDate}>{shortDate(value.startDate, !value.endDate || value.endDate.slice(0, 4) !== value.startDate.slice(0, 4))}</time>{value.endDate && <> – <time dateTime={value.endDate}>{shortDate(value.endDate, true)}</time></>}</span></dd></div>
      <div><dt><Icon name="energy" />Enerji hedefi</dt><dd>{target === null ? 'Belirtilmemiş' : `${target} kcal`}</dd></div>
      <div className={`program-view-planned ${dayTotal === null ? '' : targetTone(dayTotal, target)}`}><dt><Icon name="meal" />{dayLabels[day]} planı</dt><dd>{dayTotal === null ? '—' : `${formatNumber(dayTotal, 0)} kcal`}{dayTotal !== null && target ? <em>%{Math.round(dayTotal / target * 100)}</em> : null}</dd></div>
      <div><dt><Icon name="water" />Su hedefi</dt><dd>{value.dailyWaterTargetMl === null ? 'Belirtilmemiş' : `${value.dailyWaterTargetMl} mL`}</dd></div>
      {macros.some(([, percent]) => percent !== null) && <div><dt><Icon name="chart" />Makro hedefi</dt><dd>{macros.map(([label, percent]) => <span key={label} className="program-view-macro">{label} %{percent ?? '—'}</span>)}</dd></div>}
    </dl>
    {days.length > 0 && <div className="plan-summary-days program-view-days" role="group" aria-label="Program günü">{days.map(item => <button key={item} type="button" aria-pressed={item === day} onClick={() => setPicked(item)}>{dayLabels[item]}</button>)}</div>}
    <div className="program-view-meals">{mealOrder.map(type => {
      const rows = ordered(dayItems.filter(row => row.mealType === type))
      if (!rows.length) return null
      const mealTotal = total(rows)
      return <section className="program-meal" key={type} aria-label={`${dayLabels[day]} · ${mealLabels[type]}`}>
        <header><h4>{mealLabels[type]}</h4>{mealTotal !== null && <span>{formatNumber(mealTotal, 0)} kcal</span>}</header>
        <ul>{rows.map((item, i) => {
          const food = item.foodItemId ? foods?.get(item.foodItemId) : undefined
          const itemKcal = kcal(item)
          const alternative = item.alternativeGroupId && rows[i - 1]?.alternativeGroupId === item.alternativeGroupId
          return <li key={item.id} className={alternative ? 'is-alternative' : undefined}>
            {alternative && <span className="program-food-or" aria-hidden="true">veya</span>}
            <FoodIcon category={food?.category ?? ''} />
            <div><strong className="plan-description">{item.description}</strong>
              <small>{item.recommendedQuantity ?? 'Miktar belirtilmemiş'}{item.dayOfWeek === null && days.length > 0 && ' · Her gün'}</small>
              {item.alternativeGroupId && <span className="neutral-badge">Alternatif {groups.indexOf(item.alternativeGroupId) + 1}</span>}
            </div>
            {itemKcal !== null && <span className="program-food-kcal">{formatNumber(itemKcal, 0)} kcal</span>}
          </li>
        })}</ul>
      </section>
    })}</div>
    {groups.length > 0 && <p>Aynı gruptaki öneriler birbirinin alternatifidir; birlikte tüketim zorunluluğu oluşturmaz.</p>}
  </div>
}
