import { t } from '../i18n'

const ROWS = 3

/**
 * Stands in for the billboard rows while they load. Each row matches the real one (poster box, title, details,
 * synopsis lines, time buttons) so the page below does not jump when the data arrives.
 */
export function BillboardSkeleton() {
  return (
    <div role="status" className="mt-4 border-t border-rule">
      <span className="sr-only">{t.billboard.loading}</span>
      <div aria-hidden="true">
        {Array.from({ length: ROWS }, (_, i) => (
          <div key={i} data-skeleton-row className="flex gap-4 border-b border-rule py-5 sm:gap-6">
            <div className="h-30 w-20 shrink-0 rounded-sm bg-paper-2 sm:h-36 sm:w-24" />
            <div className="min-w-0 flex-1">
              <div className="h-9 w-2/3 rounded-sm bg-paper-2" />
              <div className="mt-2.5 h-5 w-1/3 rounded-sm bg-paper-2" />
              <div className="mt-3 h-4 w-full rounded-sm bg-paper-2" />
              <div className="mt-2 h-4 w-4/5 rounded-sm bg-paper-2" />
              <div className="mt-4 flex gap-2">
                <div className="h-10 w-20 rounded bg-paper-2" />
                <div className="h-10 w-20 rounded bg-paper-2" />
              </div>
            </div>
          </div>
        ))}
      </div>
    </div>
  )
}
