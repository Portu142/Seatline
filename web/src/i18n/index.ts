import { en, type Messages } from './en'
import { es } from './es'

export type Language = 'en' | 'es'

/** The first language in the device's preference list that we support; English otherwise. */
export function detectLanguage(preferred: readonly string[]): Language {
  for (const tag of preferred) {
    const primary = tag.toLowerCase().split('-')[0]
    if (primary === 'es') return 'es'
    if (primary === 'en') return 'en'
  }
  return 'en'
}

const browserLanguages = typeof navigator === 'undefined' ? [] : (navigator.languages ?? [navigator.language])

/** Chosen once, from the device language. There is no switcher. */
export const language: Language = detectLanguage(browserLanguages)

/** BCP 47 locale for dates and prices. */
export const locale = language === 'es' ? 'es-ES' : 'en-GB'

export const t: Messages = language === 'es' ? es : en
