type Entry = { code: string; name: string; label: string; units: string[]; sourceUrl: string }
declare const __LAB_ANALYTE_CATALOG__: { version: string; entries: Entry[] }

// Public terminology only; no patient data, preferences or network requests.
// Vite reads the API's exact embedded manifest without exposing backend files.
export const labAnalyteOptions = __LAB_ANALYTE_CATALOG__.entries.flatMap(entry =>
  entry.units.map(unit => ({ key: `${entry.code}|${unit}`, code: entry.code, name: entry.name, unit, label: `${entry.label} · ${unit}` })))
