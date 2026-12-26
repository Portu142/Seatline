import { Link } from 'react-router'
import { t } from '../i18n'
import { chooseStorage, useStorageChoice, type StorageChoice } from '../lib/storageChoice'

/**
 * Asks once what may be kept on this device. It sits in the page, under the header, instead of floating over it: on a
 * phone the bottom of the screen belongs to the purchase bar. Both answers weigh the same.
 */
export function CookieNotice() {
  const choice = useStorageChoice()
  if (choice !== null) return null

  const answer = (value: StorageChoice) => {
    chooseStorage(value)
    // The buttons are gone, and the focus with them.
    document.getElementById('main')?.focus({ preventScroll: true })
  }
  return (
    <section aria-labelledby="cookie-notice" className="border-b border-rule bg-paper-2">
      <div className="mx-auto flex max-w-6xl flex-col gap-x-8 gap-y-3 px-4 py-4 sm:px-6 md:flex-row md:items-center md:justify-between">
        <div className="max-w-2xl text-sm">
          <p id="cookie-notice" className="font-semibold text-ink">
            {t.cookies.noticeTitle}
          </p>
          <p className="mt-1 text-ink-soft">
            {t.cookies.notice}{' '}
            <Link to="/cookies" className="font-medium text-ink underline underline-offset-4">
              {t.cookies.more}
            </Link>
          </p>
        </div>
        <div className="flex shrink-0 flex-wrap gap-2">
          <button type="button" onClick={() => answer('necessary')} className="btn-secondary min-h-11">
            {t.cookies.necessary}
          </button>
          <button type="button" onClick={() => answer('all')} className="btn-secondary min-h-11">
            {t.cookies.accept}
          </button>
        </div>
      </div>
    </section>
  )
}
