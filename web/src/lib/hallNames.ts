import { t } from '../i18n'
import type { Messages } from '../i18n/en'

/**
 * A hall's name as the page shows it. The API stores a numbered hall as "Hall 4", which is "Sala 4" in Spanish; any
 * other name is shown as typed.
 */
export function hallName(name: string, messages: Messages = t): string {
  const numbered = /^Hall ([0-9]+)$/.exec(name)
  return numbered ? messages.halls.numbered(numbered[1]) : name
}
