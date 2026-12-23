import type { LabResultHistoryItem } from './labReportApi'

// The values a dietitian checks first in a lab report. A card only reads codes that exist in the
// shared analyte manifest; codes added there later light up without changes here.
export const keyLabValues = [
  { group: 'Şeker', title: 'Glukoz', codes: ['2345-7'] },
  { group: 'Şeker', title: 'HbA1c', codes: ['4548-4'] },
  { group: 'Lipid', title: 'Total kolesterol', codes: ['2093-3'] },
  { group: 'Lipid', title: 'LDL kolesterol', codes: ['13457-7', '18262-6'] },
  { group: 'Lipid', title: 'HDL kolesterol', codes: ['2085-9'] },
  { group: 'Lipid', title: 'Trigliserid', codes: ['2571-8'] },
  { group: 'Kan ve demir', title: 'Hemoglobin', codes: ['718-7'] },
  { group: 'Kan ve demir', title: 'Ferritin', codes: ['2276-4'] },
  { group: 'Vitamin', title: 'B12 vitamini', codes: ['2132-9'] },
  { group: 'Vitamin', title: 'D vitamini (25-OH)', codes: ['62292-8'] },
  { group: 'Tiroid', title: 'TSH', codes: ['3016-3'] },
  { group: 'Karaciğer', title: 'ALT', codes: ['1742-6'] },
] as const

export const labHistoryTime = (row: LabResultHistoryItem) => row.dateAt ? Date.parse(row.dateAt) : row.date ? Date.parse(row.date) : null
// Only an exact (=) numeric value with a known date is a chart point; everything else stays in the table.
export const isPlottedLabRow = (row: LabResultHistoryItem) => row.comparator === 'equal' && row.value !== null && labHistoryTime(row) !== null
export const plottedLabRows = (rows: LabResultHistoryItem[]) => rows.filter(isPlottedLabRow).sort((a, b) => labHistoryTime(a)! - labHistoryTime(b)!)

// Shows the value as recorded: rounding could print a flagged 100,4 as "100" or a TSH of 0,008 as "0,01".
// Six digits only drop the floating point noise of computed differences and axis ticks.
export const formatLabNumber = (value: number) => new Intl.NumberFormat('tr-TR', { maximumFractionDigits: 6 }).format(value)

