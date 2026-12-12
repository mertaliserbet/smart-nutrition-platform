import type { CSSProperties } from 'react'
import { Icon } from '../../core/components/Icon'
import { foodCategories } from './foodCategories'

/** Limely food icon in its category colours; free-text suggestions get the utensils icon. */
export function FoodIcon({ category }: { category: string }) {
  const style = foodCategories[category]
  if (!style) return <span className="plan-food-icon is-free" aria-hidden="true"><Icon name="utensils" /></span>
  return <span className="plan-food-icon" aria-hidden="true" style={{ background: style.background, color: style.color } as CSSProperties}>
    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" strokeWidth="1.65" strokeLinecap="round" strokeLinejoin="round"><use href={`/limely/besin/limely-food-sprite.svg#limely-food-${category}`} /></svg>
  </span>
}
