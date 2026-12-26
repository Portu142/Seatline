import { lazy, type ComponentType } from 'react'
import { NeedsConnection } from '../components/NeedsConnection'
import { t } from '../i18n'

/** What the browsers, and Vite for a style, say when a file did not arrive or the server answered its page instead. */
const NOT_ARRIVED = /dynamically imported module|module script failed|JavaScript MIME type|preload CSS/i

/**
 * A page that is downloaded when it is opened. If its file does not arrive, for lack of a connection or because a newer
 * version took it away, it says so. The browser does not ask for the file again until the whole page reloads.
 */
export function lazyPage<Name extends string>(load: () => Promise<Record<Name, ComponentType>>, name: Name) {
  return lazy(async () => {
    try {
      return { default: (await load())[name] }
    } catch (error) {
      console.error(error)
      const why = error instanceof Error && NOT_ARRIVED.test(error.message) ? t.connection.missing : t.errors.generic
      return { default: () => <NeedsConnection why={why} onRetry={() => window.location.reload()} /> }
    }
  })
}
