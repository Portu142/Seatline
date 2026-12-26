import { t } from '../i18n'
import { ListSkeleton } from './ListSkeleton'

/** In place of a page while its code arrives. As tall as the screen, so the footer does not jump. */
export function PageLoading() {
  return (
    <div className="min-h-screen animate-[row-in_300ms_ease-out_150ms_both] py-12">
      <div aria-hidden="true" className="h-14 w-1/2 max-w-sm rounded-sm bg-paper-2" />
      <ListSkeleton label={t.loadingPage} className="mt-8" />
    </div>
  )
}
