// Local-only demo seed: one dietitian + several linked clients with synthetic data.
// Uses the running API for every record (same validation as the apps). Only two flags
// that need an admin/email round-trip locally are set with SQL through the compose container.
// Usage: node tools/dev-seed/seed-demo.mjs [--api http://localhost:5052]
// Re-running is safe: an account that already logs in is reused and its data is not duplicated.
import { execFileSync } from 'node:child_process'

const API = process.argv.includes('--api') ? process.argv[process.argv.indexOf('--api') + 1] : 'http://localhost:5052'
const CONTAINER = 'smart-nutrition-postgres'
const PASSWORD = 'Limely2026!' // synthetic local test password, shared by every demo account

const DIETITIAN = { email: 'ugur.diyetisyen@limely.test', name: 'Uğur Çetin', license: 'Sentetik demo diyetisyen hesabı (yerel geliştirme).' }
const CLIENTS = [
  { email: 'mert.danisan@limely.test', name: 'Mert Ali Şerbet', startKg: 86.4, trend: -0.35, waist: 94, fat: 24.5 },
  { email: 'ayse.danisan@limely.test', name: 'Ayşe Yılmaz', startKg: 68.2, trend: -0.2, waist: 78, fat: 29.1 },
  { email: 'can.danisan@limely.test', name: 'Can Demir', startKg: 74.0, trend: 0.15, waist: 82, fat: 17.8 },
  { email: 'zeynep.danisan@limely.test', name: 'Zeynep Kaya', startKg: 61.5, trend: -0.1, waist: 70, fat: 25.3 },
]
const DAYS = 14

const FOODS = {
  breakfast: [
    [['Haşlanmış yumurta', 100, 155, 13, 1.1, 11], ['Beyaz peynir', 40, 106, 7, 0.6, 8.4], ['Tam buğday ekmeği', 50, 124, 4.5, 21, 1.7], ['Domates-salatalık', 150, 27, 1.2, 5.4, 0.3]],
    [['Yulaf ezmesi', 50, 190, 6.5, 33, 3.4], ['Süt (yarım yağlı)', 200, 92, 6.6, 9.6, 3], ['Muz', 100, 89, 1.1, 23, 0.3], ['Ceviz', 15, 98, 2.3, 2, 9.8]],
    [['Menemen', 200, 210, 11, 9, 14], ['Tam buğday ekmeği', 50, 124, 4.5, 21, 1.7], ['Zeytin', 30, 44, 0.3, 1.8, 4.3]],
  ],
  lunch: [
    [['Izgara tavuk göğsü', 150, 248, 46, 0, 5.4], ['Bulgur pilavı', 150, 180, 5, 34, 3], ['Mevsim salata', 150, 45, 1.5, 7, 1.5]],
    [['Mercimek çorbası', 250, 175, 10, 27, 3], ['Ton balıklı salata', 200, 220, 22, 8, 11], ['Tam buğday ekmeği', 30, 74, 2.7, 12.6, 1]],
    [['Kuru fasulye', 200, 240, 15, 38, 3.5], ['Pirinç pilavı', 100, 130, 2.7, 28, 0.3], ['Cacık', 150, 75, 4.5, 5, 4]],
  ],
  dinner: [
    [['Fırında somon', 150, 312, 31, 0, 20], ['Buharda brokoli', 150, 52, 4, 10, 0.6], ['Yoğurt', 150, 92, 5.3, 7, 4.9]],
    [['Zeytinyağlı taze fasulye', 250, 180, 4, 18, 10], ['Yoğurt', 150, 92, 5.3, 7, 4.9], ['Tam buğday ekmeği', 30, 74, 2.7, 12.6, 1]],
    [['Izgara köfte', 150, 330, 27, 6, 22], ['Közlenmiş sebze', 200, 90, 3, 14, 3], ['Ayran', 200, 76, 3.4, 5.6, 3.8]],
  ],
  snack: [
    [['Elma', 150, 78, 0.4, 21, 0.3], ['Badem', 20, 116, 4.2, 4.3, 10]],
    [['Kefir', 200, 120, 6.6, 9, 6]],
    [['Kuru kayısı', 30, 72, 1, 19, 0.2], ['Lor peyniri', 50, 49, 6, 1.5, 2]],
  ],
}
const HOURS = { breakfast: 8, lunch: 13, dinner: 19, snack: 16 }
const COMMENTS = [
  ['Porsiyon dengesi güzel, protein yeterli görünüyor.', 'Teşekkürler, böyle devam etmeye çalışacağım.'],
  ['Ekmeği bir dilime indirmeyi deneyelim mi?', 'Tamam, yarından itibaren tek dilim.'],
  ['Sebze miktarını artırman çok iyi olmuş.', 'Közlenmiş sebzeyi çok sevdim :)'],
  ['Akşam öğününü biraz daha erken saate çekebilir misin?', 'İş çıkışı zor oluyor ama deneyeceğim.'],
]
const TASKS = ['Günde en az 2 litre su iç', 'Haftada 3 gün 30 dakika yürüyüş yap', 'Akşam 21:00 sonrası atıştırma yapma', 'Haftalık tartı ölçümünü pazartesi sabahı gir']
const LABS = [
  ['2345-7', 'Glukoz', 'mg/dL', 92, '70-100', 70, 100],
  ['2093-3', 'Total kolesterol', 'mg/dL', 212, '<200', null, 200],
  ['718-7', 'Hemoglobin', 'g/dL', 14.1, '13.5-17.5', 13.5, 17.5],
  ['2132-9', 'B12 vitamini', 'pg/mL', 285, '200-900', 200, 900],
]

const iso = (d) => d.toISOString().replace(/\.\d{3}Z$/, 'Z')
const dateOnly = (d) => d.toISOString().slice(0, 10)
const dayAt = (daysAgo, hour, minute = 0) => {
  const d = new Date(); d.setDate(d.getDate() - daysAgo); d.setHours(hour, minute, 0, 0); return d
}
const pick = (list, i) => list[i % list.length]

async function call(method, path, { token, body, ok = [200, 201, 204] } = {}) {
  const res = await fetch(API + path, {
    method,
    headers: { ...(body ? { 'Content-Type': 'application/json' } : {}), ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    body: body ? JSON.stringify(body) : undefined,
  })
  if (res.status === 429) { // login is rate limited (10/min); wait out the window
    console.log('  hız sınırı, 60 sn bekleniyor...'); await new Promise((r) => setTimeout(r, 61000))
    return call(method, path, { token, body, ok })
  }
  const text = await res.text()
  const data = text ? JSON.parse(text) : null
  if (!ok.includes(res.status)) throw new Error(`${method} ${path} -> ${res.status} ${text.slice(0, 300)}`)
  return { status: res.status, data }
}
const login = async (email) => {
  const r = await call('POST', '/api/v1/auth/login', { body: { email, password: PASSWORD }, ok: [200, 401] })
  return r.status === 200 ? r.data.accessToken : null
}
const sql = (statement) => execFileSync('docker', ['exec', CONTAINER, 'psql', '-U', 'smart_nutrition', '-d', 'smart_nutrition', '-v', 'ON_ERROR_STOP=1', '-tAc', statement], { encoding: 'utf8' }).trim()
const lit = (s) => `'${s.replace(/'/g, "''")}'`
// Local shortcut: replaces the Mailpit link and admin approval round-trips.
const markVerified = (email) => sql(`UPDATE users SET is_email_verified = true, email_verification_token_hash = NULL, email_verification_expires_at = NULL WHERE email = upper(${lit(email)})`)
const all = async (path, token) => (await call('GET', `${path}${path.includes('?') ? '&' : '?'}page=1&pageSize=100`, { token })).data

async function ensureDietitian() {
  let token = await login(DIETITIAN.email)
  const created = !token
  if (created) {
    await call('POST', '/api/v1/dietitians/apply', { body: { email: DIETITIAN.email, password: PASSWORD, displayName: DIETITIAN.name, licenseInfo: DIETITIAN.license } })
    markVerified(DIETITIAN.email)
    sql(`UPDATE dietitian_profiles SET is_verified = true WHERE user_id = (SELECT id FROM users WHERE email = upper(${lit(DIETITIAN.email)}))`)
    token = await login(DIETITIAN.email)
  }
  const me = (await call('GET', '/api/v1/dietitians/me', { token })).data
  console.log(`${created ? 'oluşturuldu' : 'mevcut'}: ${DIETITIAN.name} <${DIETITIAN.email}>`)
  return { token, profileId: me.id ?? me.profileId }
}

async function ensureClient(client) {
  let token = await login(client.email)
  const created = !token
  if (created) {
    await call('POST', '/api/v1/auth/register', { body: { email: client.email, password: PASSWORD, displayName: client.name } })
    markVerified(client.email)
    token = await login(client.email)
  }
  console.log(`${created ? 'oluşturuldu' : 'mevcut'}: ${client.name} <${client.email}>`)
  return { token, created }
}

async function link(dietitian, client) {
  let rel = (await all('/api/v1/dietitian-relationships', client.token)).items.find((x) => x.status === 'active')
  if (!rel) {
    rel = (await call('POST', '/api/v1/dietitian-relationships', { token: client.token, body: { dietitianId: dietitian.profileId } })).data
    await call('POST', `/api/v1/dietitian-relationships/${rel.id}/accept`, { token: dietitian.token })
  }
  // 422 = category switched off in this API's config (Relationships:Sharing:*Enabled); 409 = already granted.
  const off = []
  for (const category of ['nutrition_plans', 'meal_logs', 'body_measurements', 'client_tasks', 'water_logs']) {
    const r = await call('POST', '/api/v1/data-sharing-permissions', { token: client.token, body: { relationshipId: rel.id, category, isGranted: true }, ok: [200, 201, 409, 422] })
    if (r.status === 422) off.push(category)
  }
  if (off.length) console.log(`  paylaşım kapalı (API ayarı): ${off.join(', ')}`)
  return rel.id
}

async function shareLabs(client, relationshipId) {
  // The policy sits under `policy`; it is null unless LabReports synthetic mode and its storage path are set locally.
  const { policy, canShare } = (await call('GET', '/api/v1/consent-records/policy', { token: client.token })).data
  if (!policy || !canShare) throw new Error('tahlil paylaşımı bu API ayarında kapalı (LabReports:SyntheticDevelopmentEnabled, LocalStoragePath, Relationships:Sharing:LabReportsEnabled)')
  const consent = (await call('POST', '/api/v1/consent-records', { token: client.token,
    body: { relationshipId, consentType: 'lab_report_sharing', scope: 'relationship', granted: true, policyVersion: policy.policyVersion } })).data
  await call('POST', '/api/v1/data-sharing-permissions', { token: client.token,
    body: { relationshipId, category: 'lab_reports', isGranted: true, consentRecordId: consent.id }, ok: [200, 201, 409] })
}

async function seedClientData(index, profile, client, dietitian, clientId) {
  const mealIds = []
  for (let day = DAYS - 1; day >= 0; day--) {
    const types = day % 3 === 0 ? ['breakfast', 'lunch', 'snack', 'dinner'] : ['breakfast', 'lunch', 'dinner']
    for (const [t, type] of types.entries()) {
      if (day === 0 && HOURS[type] > new Date().getHours()) continue // no future meals
      const items = pick(FOODS[type], day + index + t).map(([displayName, g, kcal, p, c, f]) =>
        ({ displayName, isEstimated: false, quantityGrams: g, caloriesKcal: kcal, proteinGrams: p, carbsGrams: c, fatGrams: f }))
      const meal = (await call('POST', '/api/v1/meal-logs', { token: client.token,
        body: { mealType: type, consumedAt: iso(dayAt(day, HOURS[type], (index * 7) % 50)), source: 'manual', items } })).data
      mealIds.push(meal.id)
    }
    for (let w = 0; w < 5 + ((day + index) % 3); w++) {
      const at = dayAt(day, 9 + w * 2)
      if (at > new Date()) break
      await call('POST', '/api/v1/water-logs', { token: client.token, body: { amountMl: w % 2 ? 250 : 400, consumedAt: iso(at), source: 'manual' } })
    }
    if (day % 3 === 1 || day === DAYS - 1) {
      const step = (DAYS - 1 - day)
      await call('POST', '/api/v1/body-measurements', { token: client.token, body: {
        measuredAt: iso(dayAt(day, 7, 30)), source: 'manual', weightKg: +(profile.startKg + profile.trend * step).toFixed(1),
        waistCm: +(profile.waist + profile.trend * step * 0.6).toFixed(1), hipCm: +(profile.waist + 10).toFixed(1),
        bodyFatPercent: +(profile.fat + profile.trend * step * 0.2).toFixed(1) } })
    }
  }
  await call('PATCH', '/api/v1/personal-nutrition-targets', { token: client.token,
    body: { dailyCaloriesTargetKcal: 1900 - index * 100, dailyProteinTargetGrams: 110, dailyCarbsTargetGrams: 200, dailyFatTargetGrams: 65, dailyWaterTargetMl: 2500 } })

  // Dietitian side: plan, tasks, comment threads ("Mesajlar" works on meal comments).
  const start = dayAt(DAYS, 0)
  const items = []
  for (let dow = 1; dow <= 7; dow++)
    for (const type of ['breakfast', 'lunch', 'snack', 'dinner'])
      items.push({ dayOfWeek: dow, mealType: type, sortOrder: items.length,
        description: pick(FOODS[type], dow).map((x) => x[0]).join(', '), recommendedQuantity: type === 'snack' ? '1 porsiyon' : '1 tabak' })
  const plan = (await call('POST', '/api/v1/nutrition-plans', { token: dietitian.token, body: {
    clientId, title: `${profile.name.split(' ')[0]} için dengeli beslenme programı`, startDate: dateOnly(start),
    endDate: dateOnly(dayAt(-30, 0)), dailyCaloriesTargetKcal: 1900 - index * 100, dailyWaterTargetMl: 2500, items } })).data
  await call('POST', `/api/v1/nutrition-plans/${plan.id}/activate`, { token: dietitian.token })

  for (const [i, description] of TASKS.entries())
    await call('POST', '/api/v1/client-tasks', { token: dietitian.token, body: { clientId, description, dueAt: iso(dayAt(-(i + 2), 20)) } })

  for (const [i, [question, answer]] of COMMENTS.entries()) {
    const mealId = mealIds[mealIds.length - 1 - i * 3 - index]
    if (!mealId) continue
    const parent = (await call('POST', `/api/v1/meal-logs/${mealId}/comments`, { token: dietitian.token, body: { text: question } })).data
    if (i < 3) await call('POST', `/api/v1/meal-logs/${mealId}/comments`, { token: client.token, body: { text: answer, parentCommentId: parent.id } })
  }

  return mealIds.length
}

async function seedLab(dietitian, clientId, index) {
  const results = LABS.map(([testCode, testName, unit, value, rawReference, low, high]) => ({
    testCode, testName, unit, value: +(value + index * 3).toFixed(1), rawValue: String(+(value + index * 3).toFixed(1)), rawReference,
    ...(low !== null ? { referenceLow: low } : {}), referenceHigh: high, dateKind: 'collection' }))
  await call('POST', '/api/v1/lab-reports', { token: dietitian.token,
    body: { clientId, labName: 'Sentetik Demo Laboratuvarı', collectedDate: dateOnly(dayAt(10, 0)), results } })
}

const dietitian = await ensureDietitian()
for (const [index, profile] of CLIENTS.entries()) {
  const client = await ensureClient(profile)
  const relationshipId = await link(dietitian, client)
  const clientId = (await all('/api/v1/dietitian/clients', dietitian.token)).items
    .find((x) => x.displayName === profile.name)?.id
  if (!clientId) throw new Error(`clientId bulunamadı: ${profile.name}`)
  const hasMeals = (await all('/api/v1/meal-logs', client.token)).items.length > 0
  if (hasMeals) console.log('  öğün verisi zaten var, atlandı')
  else console.log(`  ${await seedClientData(index, profile, client, dietitian, clientId)} öğün eklendi`)
  // Checked separately so a later run can add labs once the local API allows them.
  try {
    const labs = await call('GET', `/api/v1/dietitian/clients/${clientId}/lab-reports?page=1&pageSize=1`, { token: dietitian.token, ok: [200, 403, 422] })
    if (labs.status === 200 && labs.data.totalCount > 0) console.log('  tahlil zaten var, atlandı')
    else { await shareLabs(client, relationshipId); await seedLab(dietitian, clientId, index); console.log('  tahlil eklendi') }
  } catch (error) { console.log(`  tahlil atlandı (${error.message.slice(0, 200)})`) }
}
console.log(`\nŞifre (tüm demo hesaplar): ${PASSWORD}`)
