import { useEffect, useMemo, useRef, useState } from 'react'
import type { DragEvent, FormEvent } from 'react'
import { Icon } from '../../core/components/Icon'
import { DateField } from '../../core/components/DateField'
import { mealLabels } from './nutritionPlanApi'
import type { MealType, NutritionPlanResponse, PlanContentRequest } from './nutritionPlanApi'
import { blankItem, copyItems, draftContent, draftSignature, planDays, planDraft, validateDraft } from './planDraft'
import type { ItemForm, PlanDraft } from './planDraft'
import { PlanConfirmation } from './PlanConfirmation'
import { defaultPortion, formatNumber, loadFoodCatalog, loadRetiredFoods, nutrition, searchFoods, servingLabel, targetTone as tone } from './foodCatalogApi'
import { FoodIcon } from './FoodIcon'
import type { CatalogFood, Nutrition } from './foodCatalogApi'
import { foodCategories, foodGroups } from './foodCategories'
import type { FoodGroup } from './foodCategories'

const shortDays = ['Her gün', 'Pzt', 'Sal', 'Çar', 'Per', 'Cum', 'Cmt', 'Paz']
const statusLabels = { draft: 'Taslak', active: 'Aktif', archived: 'Arşiv' }
const mealTypes = Object.keys(mealLabels) as MealType[]
const dragType = 'application/x-limely-plan'
const zero: Nutrition = { kcal: 0, protein: 0, carbs: 0, fat: 0 }
const macroRows = [['carbs', 'Karbonhidrat', 4], ['protein', 'Protein', 4], ['fat', 'Yağ', 9]] as const

// A group is one choice, not a list of foods to consume together.
function suggestionGroups(items: ItemForm[]) {
  const groups = new Map<string, ItemForm[]>()
  for (const item of items) {
    const key = item.group || item.key
    groups.set(key, [...(groups.get(key) ?? []), item])
  }
  return [...groups.values()]
}
const quantityText = (food: CatalogFood, portion: string, servings: number) => `${formatNumber(servings)} × ${servingLabel(food, portion)}`
const percentText = (value: number, target: number | null) => target ? `%${Math.round(value / target * 100)}` : ''

export function NutritionPlanEditor({ initial, seed, seedNote, clientName, busy, onDirtyChange, onSave, onSaveTemplate, onCancel, onCopy, onPrint, loadFoods = loadFoodCatalog }: {
  initial?: NutritionPlanResponse; seed?: PlanDraft; seedNote?: string; clientName?: string; busy: boolean; onSaveTemplate?: (value: PlanContentRequest) => Promise<string>;
  onDirtyChange?: (dirty: boolean) => void; onSave: (value: PlanContentRequest) => Promise<void>; onCancel: () => void;
  onCopy?: () => void; onPrint?: () => void; loadFoods?: () => Promise<CatalogFood[]>
}) {
  const [baseline] = useState(() => planDraft(initial))
  const [draft, setDraft] = useState(() => seed ?? baseline)
  const [day, setDay] = useState(() => draft.items[0]?.day ?? '')
  const [meal, setMeal] = useState<MealType>(() => draft.items[0]?.meal ?? 'breakfast')
  const [selected, setSelected] = useState<string | undefined>(() => draft.items[0]?.key)
  const [groups, setGroups] = useState(() => [...new Set(draft.items.flatMap(row => row.group ? [row.group] : []))])
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [focus, setFocus] = useState('')
  const [query, setQuery] = useState('')
  const [filter, setFilter] = useState<FoodGroup | ''>('')
  const [foods, setFoods] = useState<CatalogFood[]>()
  const [retiredFoods, setRetiredFoods] = useState<CatalogFood[]>([])
  const [foodError, setFoodError] = useState('')
  const [dropTarget, setDropTarget] = useState('')
  const [copyDay, setCopyDay] = useState(() => day === '1' ? '2' : '1')
  const [replaceDay, setReplaceDay] = useState(false)
  const [message, setMessage] = useState('')
  const [templateNotice, setTemplateNotice] = useState('')
  const titleInput = useRef<HTMLInputElement>(null)
  const item = draft.items.find(row => row.key === selected)
  const index = item ? draft.items.indexOf(item) + 1 : 0
  useEffect(() => { titleInput.current?.focus() }, [])
  useEffect(() => {
    let live = true
    loadFoods().then(rows => { if (live) setFoods(rows) }, () => { if (live) setFoodError('Besin kataloğu yüklenemedi. Serbest öneri ekleyebilirsiniz.') })
    return () => { live = false }
  }, [loadFoods])
  // Foods linked by an older program but retired since: they count in the totals, yet are not offered in the catalog list.
  const missing = foods ? [...new Set(draft.items.flatMap(row => row.food && !foods.some(food => food.id === row.food) ? [row.food] : []))].sort().join() : ''
  useEffect(() => {
    if (!missing) return
    let live = true
    void loadRetiredFoods(missing.split(',')).then(rows => { if (live) setRetiredFoods(rows) })
    return () => { live = false }
  }, [missing])
  const dirty = draftSignature(draft) !== draftSignature(baseline)
  useEffect(() => { onDirtyChange?.(dirty) }, [dirty, onDirtyChange])
  useEffect(() => { if (focus) document.getElementById(focus)?.focus() }, [focus])
  const byId = useMemo(() => new Map([...retiredFoods, ...foods ?? []].map(row => [row.id, row])), [foods, retiredFoods])
  const updateDraft = (value: Partial<PlanDraft>) => { setDraft(current => ({ ...current, ...value })); setErrors({}); setMessage('') }
  function nextCopyDay(value: string) { if (value === copyDay) setCopyDay(value === '7' ? '1' : String(Number(value) + 1)) }
  function selectCell(value: string, type = meal) {
    setDay(value); setMeal(type); nextCopyDay(value)
    setSelected(draft.items.find(row => row.day === value && row.meal === type)?.key)
  }
  function selectItem(row: ItemForm) { setDay(row.day); setMeal(row.meal); setSelected(row.key); nextCopyDay(row.day) }
  function update(key: string, value: Partial<ItemForm>) { updateDraft({ items: draft.items.map(row => row.key === key ? { ...row, ...value } : row) }) }
  function add(rows: ItemForm[], focusField = true) {
    if (draft.items.length + rows.length > 100) { setMessage('Lütfen 100 öğün önerisi sınırını aşmayın.'); return }
    updateDraft({ items: [...draft.items, ...rows] }); setSelected(rows[0]!.key)
    setGroups(current => [...new Set([...current, ...rows.flatMap(row => row.group ? [row.group] : [])])])
    if (focusField) setFocus(`description-${rows[0]!.key}`)
  }
  function addFood(food: CatalogFood, toDay = day, toMeal = meal) {
    const portion = defaultPortion(food)
    setDay(toDay); setMeal(toMeal); nextCopyDay(toDay)
    add([{ ...blankItem(toDay), meal: toMeal, description: food.name, food: food.id, portion, servings: 1, quantity: quantityText(food, portion, 1) }], false)
  }
  function setServings(row: ItemForm, servings: number, portion = row.portion) {
    const food = byId.get(row.food); const value = Math.min(20, Math.max(.5, Math.round(servings * 2) / 2))
    update(row.key, { servings: value, portion, ...(food ? { quantity: quantityText(food, portion, value) } : {}) })
  }
  function remove(row: ItemForm) {
    const rest = draft.items.filter(value => value.key !== row.key)
    updateDraft({ items: rest }); if (selected === row.key) setSelected(rest.find(value => value.day === row.day && value.meal === row.meal)?.key)
  }
  // An alternative group must stay in one cell, so the whole group moves together.
  function move(key: string, toDay: string, toMeal: MealType) {
    const row = draft.items.find(value => value.key === key); if (!row) return
    updateDraft({ items: draft.items.map(value => value.key === key || (row.group && value.group === row.group) ? { ...value, day: toDay, meal: toMeal } : value) })
    setDay(toDay); setMeal(toMeal); setSelected(key); nextCopyDay(toDay)
  }
  function copy(replace = false) {
    if (busy) return
    const source = draft.items.filter(row => row.day === day)
    const target = draft.items.filter(row => row.day === copyDay)
    if (!source.length || day === copyDay || day === '') { setMessage('Farklı bir haftalık kaynak ve hedef gün seçin.'); return }
    if (draft.items.length - (replace ? target.length : 0) + source.length > 100) { setMessage('Kopyalama 100 öğün önerisi sınırını aşıyor.'); return }
    if (target.length && !replace) { setReplaceDay(true); return }
    const copied = copyItems(source, copyDay)
    const targetIndex = draft.items.findIndex(row => row.day === copyDay)
    const kept = draft.items.filter(row => !replace || row.day !== copyDay)
    kept.splice(targetIndex < 0 ? kept.length : targetIndex, 0, ...copied)
    updateDraft({ items: kept }); setGroups(current => [...new Set([...current, ...copied.flatMap(row => row.group ? [row.group] : [])])])
    setDay(copyDay); setCopyDay(day); setMeal(copied[0]!.meal); setSelected(copied[0]!.key); setReplaceDay(false)
  }
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); if (busy) return
    if (showErrors(validateDraft(draft))) return
    await onSave(draftContent(draft))
  }
  function showErrors(found: Record<string, string>) {
    setErrors(found)
    const first = Object.keys(found)[0]
    if (!first) return false
    const invalid = draft.items.find(row => first.endsWith(row.key))
    if (invalid) selectItem(invalid)
    setFocus(first); requestAnimationFrame(() => document.getElementById(first)?.focus()); return true
  }
  // A template keeps no dates, so only date errors are ignored.
  async function saveTemplate() {
    if (!onSaveTemplate || busy) return
    const { 'plan-start': _start, 'plan-end': _end, ...found } = validateDraft(draft)
    setTemplateNotice('')
    if (showErrors(found)) return
    setTemplateNotice(await onSaveTemplate(draftContent(draft)))
  }
  function error(id: string) { return errors[id] ? <p id={`${id}-error`} className="field-error" role="alert">{errors[id]}</p> : null }
  function field(id: string) { return { 'aria-invalid': !!errors[id], 'aria-describedby': errors[id] ? `${id}-error` : undefined } }

  // Totals count linked foods only; in an alternative group the first option stands for the choice.
  function total(rows: ItemForm[]) {
    const counted = suggestionGroups(rows).map(group => group[0]!)
    return counted.reduce((sum, row) => {
      const food = byId.get(row.food); if (!food) return sum
      const value = nutrition(food, row.portion, row.servings)
      return { kcal: sum.kcal + value.kcal, protein: sum.protein + value.protein, carbs: sum.carbs + value.carbs, fat: sum.fat + value.fat }
    }, zero)
  }
  const itemsOf = (value: string) => draft.items.filter(row => row.day === '' || row.day === value)
  const kcalTarget = Number(draft.calories.replace(',', '.')) > 0 ? Number(draft.calories.replace(',', '.')) : null
  const macroTarget = (key: 'carbs' | 'protein' | 'fat', divisor: number) => kcalTarget && /^\d{1,3}$/.test(draft[key].trim()) ? kcalTarget * Number(draft[key]) / 100 / divisor : null
  const dayTotals = planDays.slice(1).map((_, i) => total(itemsOf(String(i + 1))))
  const week = dayTotals.reduce((sum, value) => ({ kcal: sum.kcal + value.kcal / 7, protein: sum.protein + value.protein / 7, carbs: sum.carbs + value.carbs / 7, fat: sum.fat + value.fat / 7 }), zero)
  const summaryItems = day === '' ? draft.items.filter(row => row.day === '') : itemsOf(day)
  const summary = total(summaryItems)
  const unlinked = summaryItems.filter(row => !byId.has(row.food)).length
  const energy = summary.carbs * 4 + summary.protein * 4 + summary.fat * 9
  const share = (value: number) => energy ? Math.round(value / energy * 100) : 0
  // Without a target there is nothing to compare against, so a bar shows the energy share instead, with no target mark or percentage.
  const energyShare = { kcal: summary.kcal > 0 ? 100 : 0, carbs: share(summary.carbs * 4), protein: share(summary.protein * 4), fat: share(summary.fat * 9) }
  const summaryRows = [['kcal', 'Enerji', 'kcal', kcalTarget] as const, ...macroRows.map(([key, label, factor]) => [key, label, 'g', macroTarget(key, factor)] as const)]
  const ring = energy ? `conic-gradient(var(--plan-carbs) 0 ${share(summary.carbs * 4)}%, var(--plan-protein) 0 ${share(summary.carbs * 4) + share(summary.protein * 4)}%, var(--plan-fat) 0 100%)` : undefined
  const { rows: visibleFoods, similar } = searchFoods((foods ?? []).filter(row => !filter || foodCategories[row.category]?.group === filter), query)

  function dragPayload(event: DragEvent, value: { food?: string; item?: string }) {
    event.dataTransfer.setData(dragType, JSON.stringify(value)); event.dataTransfer.setData('text/plain', value.food ? byId.get(value.food)?.name ?? '' : '')
    event.dataTransfer.effectAllowed = value.food ? 'copy' : 'move'
  }
  function dropZone(target: string, toDay: string, toMeal: MealType) {
    return {
      onDragOver: (event: DragEvent) => { if (busy || !event.dataTransfer.types.includes(dragType)) return; event.preventDefault(); setDropTarget(target) },
      onDragLeave: (event: DragEvent) => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setDropTarget(current => current === target ? '' : current) },
      onDrop: (event: DragEvent) => {
        event.preventDefault(); setDropTarget(''); if (busy) return
        let value: { food?: string; item?: string }
        try { value = JSON.parse(event.dataTransfer.getData(dragType)) as typeof value } catch { return }
        const food = value.food ? byId.get(value.food) : undefined
        if (food) addFood(food, toDay, toMeal)
        else if (value.item) move(value.item, toDay, toMeal)
      },
    }
  }
  function card(row: ItemForm) {
    const food = byId.get(row.food); const value = food ? nutrition(food, row.portion, row.servings) : undefined; const name = row.description || 'Boş öneri'
    return <div className="plan-card" draggable={!busy} onDragStart={event => dragPayload(event, { item: row.key })}>
      <button type="button" className="plan-suggestion-card" aria-label={`${name} önerisini düzenle`} aria-pressed={selected === row.key} onClick={() => selectItem(row)}>
        <FoodIcon category={food?.category ?? ''} />
        <span><strong>{row.description || 'Açıklama ekleyin'}</strong>
          {!row.food && <span>{row.quantity || 'Miktar belirtilmemiş'}</span>}
          {value && <span>{formatNumber(value.kcal, 0)} kcal</span>}
          {row.day === '' && <small>Her gün</small>}</span>
      </button>
      <div className="plan-card-actions">
        {row.food && <span className="plan-stepper">
          <button type="button" aria-label={`${name} porsiyon azalt`} disabled={row.servings <= .5} onClick={() => setServings(row, row.servings - .5)}>−</button>
          <output aria-label={`${name} porsiyon`}>{formatNumber(row.servings)}</output>
          <button type="button" aria-label={`${name} porsiyon artır`} disabled={row.servings >= 20} onClick={() => setServings(row, row.servings + .5)}>+</button>
        </span>}
        <button type="button" className="plan-card-remove" aria-label={`${name} kaldır`} onClick={() => remove(row)}><Icon name="close" /></button>
      </div>
    </div>
  }
  const cards = (rows: ItemForm[]) => suggestionGroups(rows).map(group => <div key={group[0]!.key} className={group[0]!.group ? 'plan-alternatives' : 'plan-independent'}>
    {group[0]!.group && <small>Alternatif {groups.indexOf(group[0]!.group) + 1} · Birini seçin</small>}
    {group.map((row, i) => <div key={row.key}>{i > 0 && <span className="plan-or">veya</span>}{card(row)}</div>)}
  </div>)
  const food = item ? byId.get(item.food) : undefined

  return <form className="nutrition-editor plan-workbench" aria-label="Beslenme programı formu" noValidate onSubmit={event => { void submit(event) }}>
    <fieldset className="plan-workbench-fields" disabled={busy}>
      <legend className="sr-only">Program düzenleyici</legend>
      <button className="plan-return" type="button" onClick={onCancel}><Icon name="back" />{clientName ? `${clientName} · Programlara dön` : 'Programlara dön'}</button>
      <header className="plan-editor-heading">
        <h2>Beslenme programı oluşturucu</h2>
        <label className="sr-only" htmlFor="plan-title">Program başlığı</label><input ref={titleInput} className="plan-title-input" id="plan-title" {...field('plan-title')} value={draft.title} placeholder="Program adını yazın" required onChange={event => updateDraft({ title: event.target.value })} />{error('plan-title')}
        <p>{clientName && <strong>Hedef danışan: {clientName}</strong>}<span>{initial ? `${statusLabels[initial.status]} · Sürüm ${initial.versionNumber}` : 'Yeni taslak'}</span></p>
        <div className="plan-editor-actions">
          {onCopy && <button className="button button-secondary" type="button" onClick={onCopy}><Icon name="layers" />Kendi programımdan kopyala</button>}
          {onSaveTemplate && <button className="button button-secondary" type="button" onClick={() => { void saveTemplate() }}><Icon name="database" />Şablon olarak kaydet</button>}
          {onPrint && <button className="button button-secondary" type="button" onClick={onPrint}><Icon name="download" />Yazdır</button>}
          <button className="button button-primary" type="submit"><Icon name="check" />{busy ? 'Kaydediliyor…' : initial ? 'Yeni sürüm kaydet' : 'Taslak oluştur'}</button>
          <button className="button button-secondary" type="button" onClick={onCancel}><Icon name="close" />Vazgeç</button>
        </div>
        {templateNotice && <p className="plan-template-notice" role="status">{templateNotice}</p>}
        <div className="plan-save-state" role="status">{dirty ? 'Kaydedilmemiş değişiklikler var' : 'Değişiklik yok'}</div>
        <small>Kaydetmek ayrı bir işlemdir. Taslağı danışana atamak için program listesinden etkinleştirin.</small>
        {onPrint && <small>Yazdır, kayıtlı sürümü açar. Bu sayfadaki değişiklikleri yazdırmadan önce kaydedin.</small>}
      </header>
      {seed && <p className="plan-editor-note">{seedNote ?? 'Yalnız öğün yapısı kopyalandı. Serbest metin kişiye özel bilgi içerebilir; açıklama ve miktarları kaydetmeden önce inceleyin. Başlık, tarihler ve hedefleri bu danışan için girin.'}</p>}
      <div className="plan-top-row">
        <section className="plan-workbench-card plan-goals" aria-labelledby="plan-goals-title">
          <h3 id="plan-goals-title">Hedef</h3>
          <div className="plan-goal-fields">
            <div className="form-field"><label htmlFor="plan-start">Başlangıç tarihi</label><DateField id="plan-start" {...field('plan-start')} type="date" value={draft.start} required onChange={event => updateDraft({ start: event.target.value })} />{error('plan-start')}</div>
            <div className="form-field"><label htmlFor="plan-end">Bitiş tarihi <small>(isteğe bağlı)</small></label><DateField id="plan-end" {...field('plan-end')} type="date" value={draft.end} onChange={event => updateDraft({ end: event.target.value })} />{error('plan-end')}</div>
            <div className="form-field"><label htmlFor="plan-kcal">Günlük enerji hedefi <small>(kcal, isteğe bağlı)</small></label><input id="plan-kcal" {...field('plan-kcal')} inputMode="decimal" value={draft.calories} placeholder="Belirtilmemiş" onChange={event => updateDraft({ calories: event.target.value })} />{error('plan-kcal')}</div>
            <div className="form-field"><label htmlFor="plan-water">Günlük su hedefi <small>(mL, isteğe bağlı)</small></label><input id="plan-water" {...field('plan-water')} inputMode="decimal" value={draft.water} placeholder="Belirtilmemiş" onChange={event => updateDraft({ water: event.target.value })} />{error('plan-water')}</div>
          </div>
          <div className="plan-macro-fields" role="group" aria-label="Makro dağılımı hedefi">
            {macroRows.map(([key, label]) => <div className="form-field" key={key}><label htmlFor={`plan-${key}`}>{label} <small>(%)</small></label>
              <input id={`plan-${key}`} {...field('plan-carbs')} inputMode="numeric" value={draft[key]} placeholder="—" onChange={event => updateDraft({ [key]: event.target.value })} /></div>)}
          </div>
          {error('plan-carbs')}
          <p>Hafta ortalaması: <strong>{formatNumber(week.kcal, 0)} kcal</strong> · KH {formatNumber(week.carbs, 0)} g · P {formatNumber(week.protein, 0)} g · Y {formatNumber(week.fat, 0)} g. Makro yüzdeleri boş kalabilir; doluysa toplamı 100 olmalı.</p>
        </section>
        <section className="plan-workbench-card plan-daily-summary" aria-labelledby="plan-summary-title">
          <header><h3 id="plan-summary-title">{planDays[Number(day)]} · program özeti</h3>
            <div className="plan-summary-days" role="group" aria-label="Program günü">{planDays.map((label, i) => <button key={label} type="button" aria-label={label} aria-pressed={day === (i ? String(i) : '')} onClick={() => selectCell(i ? String(i) : '')}>{shortDays[i]}</button>)}</div>
          </header>
          <div className="plan-summary-body">
            <div className="plan-summary-ring">
              <div className="plan-macro-ring" style={{ background: ring }}><span>{energy ? `${formatNumber(summary.kcal, 0)} kcal` : 'Veri yok'}</span></div>
              {energy ? <ul aria-label="Makro dağılımı">{macroRows.map(([key, label, factor]) => <li key={key} className={`is-${key}`}>{label === 'Karbonhidrat' ? 'KH' : label === 'Protein' ? 'P' : 'Y'} %{share(summary[key] * factor)}</li>)}</ul> : <small>Katalogdan besin ekleyin</small>}
            </div>
            <div className="plan-summary-metrics">
              {summaryRows.map(([key, label, unit, target]) => {
                const value = summary[key]; const width = target ? Math.min(value / target, 1.2) / 1.2 * 100 : energyShare[key]
                return <div key={key} className={`is-${key}`}>
                  <div><strong>{label}</strong><span>{formatNumber(value, 0)}{target ? ` / ${formatNumber(target, 0)}` : ''} {unit}</span>{target ? <em className={tone(value, target)}>{percentText(value, target)}</em> : null}</div>
                  <div className="plan-track" aria-hidden="true"><i style={{ width: `${width}%` }} />{target ? <b style={{ left: `${100 / 1.2}%` }} /> : null}</div>
                </div>
              })}
            </div>
          </div>
          <p>{summaryItems.length} öneri · {unlinked ? `${unlinked} serbest metin öneri toplama katılmaz. ` : ''}Alternatif gruplarda ilk seçenek sayılır. {summaryRows.some(([, , , target]) => !target) ? 'Hedefi olmayan barlar toplam enerjideki payı gösterir. ' : ''}Değerler proje besin veritabanından, yaklaşıktır.</p>
        </section>
      </div>
      <div className="plan-work-area">
        <aside className="plan-workbench-card plan-suggestion-panel" aria-label="Besinler">
          <h3>Besinler</h3>
          <label className="plan-search"><Icon name="search" /><span className="sr-only">Besin ara</span><input type="search" placeholder="Besin ara" value={query} onChange={event => setQuery(event.target.value)} /></label>
          <div className="plan-suggestion-filters" role="group" aria-label="Besin grubu">{([{ id: '', label: 'Tümü' }, ...foodGroups] as const).map(group => <button key={group.id} type="button" aria-pressed={filter === group.id} onClick={() => setFilter(group.id)}>{group.label}</button>)}</div>
          <div className="plan-selected-cell" aria-live="polite"><Icon name="grid" /><span>Sürükleyip bırakın ya da hücreyi seçip besine tıklayın<strong>Seçili: {planDays[Number(day)]} · {mealLabels[meal]}</strong></span></div>
          {!foods && !foodError && <p className="plan-panel-caption">Besin kataloğu yükleniyor…</p>}
          {foodError && <p className="plan-panel-caption" role="status">{foodError}</p>}
          {similar && <p className="plan-panel-caption" role="status">“{query.trim()}” listede yok. Buna benzeyenler:</p>}
          {foods && <ul className="plan-food-list" aria-label="Besin kataloğu">{visibleFoods.map(row => {
            const portion = defaultPortion(row); const value = nutrition(row, portion, 1)
            return <li key={row.id}><button type="button" draggable={!busy} aria-label={`${row.name} besinini seçili hücreye ekle`} disabled={draft.items.length >= 100}
              onDragStart={event => dragPayload(event, { food: row.id })} onClick={() => addFood(row)}>
              <FoodIcon category={row.category} /><span><strong>{row.name}</strong><small>{servingLabel(row, portion)}</small></span>
              <span className="plan-food-kcal">{row.kcal === null ? '—' : formatNumber(value.kcal, 0)}<small>kcal</small></span>
            </button></li>
          })}</ul>}
          {foods && visibleFoods.length === 0 && <p className="plan-panel-caption">{foods.length ? 'Aramaya uygun besin yok.' : 'Besin listesi henüz veritabanına yüklenmemiş.'}</p>}
          <button id="plan-add-item" className="button button-secondary" type="button" disabled={draft.items.length >= 100} onClick={() => add([{ ...blankItem(day), meal }])}><Icon name="plus" />Öğün önerisi ekle</button>{error('plan-add-item')}
          <section className="plan-item-form" aria-label="Seçili öneriyi düzenle">
            <h4>{item ? `Öğün ${index} önerisini düzenle` : 'Seçili öneri'}</h4>
            {item ? <>
              <div className="plan-item-location"><label>Gün<select aria-label={`Öğün ${index} günü`} value={item.day} onChange={event => { update(item.key, { day: event.target.value }); setDay(event.target.value) }}>{planDays.map((label, i) => <option key={label} value={i ? String(i) : ''}>{label}</option>)}</select></label>
                <label>Öğün türü<select aria-label={`Öğün ${index} türü`} value={item.meal} onChange={event => { update(item.key, { meal: event.target.value as MealType }); setMeal(event.target.value as MealType) }}>{mealTypes.map(type => <option key={type} value={type}>{mealLabels[type]}</option>)}</select></label></div>
              <label htmlFor={`description-${item.key}`}>Öğün {index} açıklaması</label><textarea id={`description-${item.key}`} {...field(`description-${item.key}`)} rows={3} value={item.description} required onChange={event => update(item.key, { description: event.target.value })} />{error(`description-${item.key}`)}
              {item.food ? <>
                <label htmlFor={`portion-${item.key}`}>Porsiyon ölçüsü</label>
                <select id={`portion-${item.key}`} value={item.portion} disabled={!food} onChange={event => setServings(item, item.servings, event.target.value)}>
                  <option value="">{food ? `${formatNumber(food.basisGrams)} g` : 'Katalog yükleniyor'}</option>{food?.portions.map(row => <option key={row.id} value={row.id}>{row.label} ({formatNumber(row.grams)} g)</option>)}
                </select>
                <p>{item.quantity}{food && ` · ${formatNumber(nutrition(food, item.portion, item.servings).kcal, 0)} kcal`}. Porsiyonu kart üzerindeki − ve + ile yarımşar değiştirin.</p>
              </> : <><label htmlFor={`quantity-${item.key}`}>Öğün {index} miktar önerisi (isteğe bağlı)</label><input id={`quantity-${item.key}`} {...field(`quantity-${item.key}`)} value={item.quantity} onChange={event => update(item.key, { quantity: event.target.value })} />{error(`quantity-${item.key}`)}</>}
              <label htmlFor={`group-${item.key}`}>Alternatif grubu</label><select id={`group-${item.key}`} {...field(`group-${item.key}`)} aria-label={`Öğün ${index} alternatif grubu`} value={item.group} onChange={event => {
                if (event.target.value === 'new') { const id = crypto.randomUUID(); setGroups(current => [...current, id]); update(item.key, { group: id }) }
                else update(item.key, { group: event.target.value })
              }}><option value="">Bağımsız öneri</option>{groups.map((group, i) => <option key={group} value={group}>Alternatif {i + 1}</option>)}<option value="new">Yeni alternatif grubu</option></select>{error(`group-${item.key}`)}
              <p>Aynı gün ve öğünde en az iki öneri bir alternatif oluşturur; birlikte tüketilmez.</p>
              <button className="button button-secondary" type="button" disabled={draft.items.length === 1} onClick={() => remove(item)}>Öğün {index} önerisini kaldır</button>
            </> : <p>Bir kartı seçin, besin ekleyin veya serbest öneri yazın.</p>}
          </section>
        </aside>
        <section className="plan-workbench-card plan-week" aria-labelledby="plan-week-title">
          <header><h3 id="plan-week-title">Haftalık ızgara</h3><div className="plan-copy-day"><label>Hedef gün<select value={copyDay} onChange={event => setCopyDay(event.target.value)}>{planDays.slice(1).map((label, i) => <option key={label} value={String(i + 1)} disabled={day === String(i + 1)}>{label}</option>)}</select></label><button className="button button-secondary" type="button" disabled={day === ''} onClick={() => copy()}><Icon name="layers" />Günü kopyala</button></div></header>
          <details className="plan-everyday" open={day === '' || draft.items.some(row => row.day === '') ? true : undefined}><summary><Icon name="refresh" />Her gün · {draft.items.filter(row => row.day === '').length} ortak öneri</summary>
            <p>Her gün önerileri haftanın tüm günlerinde geçerlidir; güne özel önerilerle birlikte gösterilir ve toplamlara eklenir.</p>
            <div>{mealTypes.map(type => <section key={type} className={dropTarget === `-${type}` ? 'is-drop-target' : ''} {...dropZone(`-${type}`, '', type)}>
              <button className="plan-cell-select" type="button" aria-pressed={day === '' && meal === type} onClick={() => selectCell('', type)}>Her gün · {mealLabels[type]} seç</button>
              {cards(draft.items.filter(row => row.day === '' && row.meal === type))}</section>)}</div>
          </details>
          <p className="plan-grid-hint">Besini bir hücreye sürükleyin; kartları hücreler arasında taşıyabilirsiniz. Klavyede hücreyi seçip besin listesinden ekleyin.</p>
          <div className="plan-week-scroll" role="region" aria-label="Haftalık program tablosu" tabIndex={0}>
            <table className="plan-week-table" aria-label="Gün ve öğün ızgarası"><thead><tr><th scope="col"><span className="sr-only">Öğün</span></th>{planDays.slice(1).map((label, i) => <th scope="col" key={label}><button type="button" aria-label={`${label} sütununu seç`} aria-pressed={day === String(i + 1)} onClick={() => selectCell(String(i + 1))}>{label}</button></th>)}</tr></thead>
              <tbody>{mealTypes.map(type => <tr key={type}><th scope="row">{mealLabels[type]}</th>{planDays.slice(1).map((label, i) => {
                const value = String(i + 1), own = draft.items.filter(row => row.day === value && row.meal === type), id = `${value}-${type}`
                const kcal = total(itemsOf(value).filter(row => row.meal === type)).kcal
                return <td key={label} className={[day === value && meal === type ? 'is-selected' : '', dropTarget === id ? 'is-drop-target' : ''].join(' ').trim() || undefined} {...dropZone(id, value, type)}>
                  <button className="plan-cell-select" type="button" aria-label={`${label} ${mealLabels[type]} hücresini seç`} aria-pressed={day === value && meal === type} onClick={() => selectCell(value, type)}>{day === value && meal === type ? 'Seçili hücre' : 'Hücreyi seç'}</button>
                  {cards(own)}
                  {!own.length && <small className="plan-cell-empty">Besin bırakın</small>}
                  {kcal > 0 && <small className="plan-cell-total">{formatNumber(kcal, 0)} kcal</small>}
                </td>
              })}</tr>)}</tbody>
              <tfoot><tr><th scope="row">Toplam</th>{dayTotals.map((value, i) => <td key={planDays[i + 1]} className={`plan-day-total ${tone(value.kcal, kcalTarget)}`}>
                <strong>{formatNumber(value.kcal, 0)}</strong><small>kcal{kcalTarget ? ` · ${percentText(value.kcal, kcalTarget)}` : ''}</small>
              </td>)}</tr></tfoot>
            </table>
          </div>
          {kcalTarget && <ul className="plan-total-legend" aria-label="Toplam renkleri"><li className="is-on-target">Hedefin ±%10'u</li><li className="is-near-target">±%20</li><li className="is-off-target">Uzak</li></ul>}
          <p className="plan-panel-caption">Serbest metin önerilerin miktarı metin olarak kalır. Her gün etiketli kartı düzenlemek tüm günlere uygulanan tek öneriyi değiştirir.</p>
        </section>
      </div>
      {message && <p className="form-message error-message" role="alert">{message}</p>}
    </fieldset>
    {replaceDay && <PlanConfirmation title="Hedef gün dolu" confirmLabel="Hedef günü değiştir" onCancel={() => setReplaceDay(false)} onConfirm={() => copy(true)}><p>{planDays[Number(copyDay)]} önerileri silinip {planDays[Number(day)]} önerileriyle değiştirilecek. Her gün önerileri korunacak.</p></PlanConfirmation>}
  </form>
}
