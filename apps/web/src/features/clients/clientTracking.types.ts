// Only closed fields from docs/04, 05 and 06. This list item is the explicit
// id/displayName subset of ClientProfile, not a full profile/dashboard DTO.
export type ClientProfileListItem = { id: string; displayName: string }
export type RecordSource = 'manual' | 'wearable' | 'ai_assisted'
export type MealType = 'breakfast' | 'lunch' | 'snack' | 'afternoon_snack' | 'dinner' | 'late_snack' | 'other'

export type MealLogItem = {
  id: string
  mealLogId: string
  foodItemId: string | null
  recipeId: string | null
  displayName: string
  quantityGrams: number | null
  caloriesKcal: number | null
  proteinGrams: number | null
  carbsGrams: number | null
  fatGrams: number | null
  isEstimated: boolean
}

export type MealLog = {
  id: string
  clientId: string
  mealType: MealType
  consumedAt: string
  note: string | null
  source: RecordSource
  foodAnalysisId: string | null
  createdAt: string
  items: MealLogItem[]
}

export type WaterLog = {
  id: string
  clientId: string
  amountMl: number
  consumedAt: string
  source: RecordSource
}

export type BodyMeasurement = {
  id: string
  clientId: string
  measuredAt: string
  weightKg: number | null
  waistCm: number | null
  hipCm: number | null
  chestCm: number | null
  bodyFatPercent: number | null
  note: string | null
  source: RecordSource
}

export type ActivityLog = {
  id: string
  clientId: string
  activityType: string
  startedAt: string
  durationMinutes: number | null
  distanceKm: number | null
  caloriesKcal: number | null
  source: RecordSource
  externalRecordId: string | null
  wearableConnectionId: string | null
}

export type LabFlag = 'low' | 'normal' | 'high' | 'unknown'

export type LabResult = {
  id: string
  labReportId: string
  testCode: string | null
  testName: string
  value: number
  unit: string
  referenceLow: number | null
  referenceHigh: number | null
  flag: LabFlag
}

export type LabReport = {
  id: string
  clientId: string
  collectedAt: string
  labName: string | null
  note: string | null
  createdAt: string
  results: LabResult[]
}

export const mealLabels: Record<MealType, string> = {
  breakfast: 'Kahvaltı', lunch: 'Öğle öğünü', snack: 'Ara öğün', afternoon_snack: 'İkindi öğünü', dinner: 'Akşam öğünü', late_snack: 'Gece öğünü', other: 'Diğer öğün',
}
