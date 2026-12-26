import { t } from '../i18n'

/** Stands in for a screening while it loads: poster, title and hall where the real ones go. */
export function ScreeningSkeleton() {
  return (
    // A full screen tall, like the page it stands in for, so the footer is not on screen before and pushed away after.
    <div role="status" data-skeleton className="min-h-screen pt-8 sm:pt-12">
      <span className="sr-only">{t.screening.loading}</span>
      <div aria-hidden="true" className="motion-safe:animate-pulse">
        <div className="h-5 w-40 rounded-sm bg-paper-2" />
        <div className="mt-3 flex gap-4 sm:gap-8">
          <div className="mt-1 h-18 w-12 shrink-0 rounded-sm bg-paper-2 sm:mt-0 sm:h-60 sm:w-40" />
          <div className="min-w-0 flex-1">
            <div className="h-9 w-3/4 rounded-sm bg-paper-2 sm:h-16" />
            <div className="mt-3 h-5 w-1/2 rounded-sm bg-paper-2" />
            <div className="mt-4 h-4 w-full max-w-prose rounded-sm bg-paper-2" />
          </div>
        </div>
        <div className="mt-8 h-72 rounded-sm bg-paper-2 sm:h-96" />
      </div>
    </div>
  )
}
