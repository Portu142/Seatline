import { useInfiniteQuery, useMutation, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { EmailViewerDialog } from '../../components/EmailViewerDialog'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import { adminEmailQueryKeys, adminEmailsApi, retryRefusal, shortenError, type AdminEmail } from '../../lib/adminEmails'
import { formatActivityTime } from '../../lib/activity'
import { humanError } from '../../lib/errors'

function outcomeText(email: AdminEmail): string {
  if (email.outcome === 'retrying') {
    return t.emails.outcomes.retrying(email.nextAttemptAt ? formatActivityTime(email.nextAttemptAt) : null)
  }
  return t.emails.outcomes[email.outcome]
}

interface RowProps {
  email: AdminEmail
  retrying: boolean
  retryDisabled: boolean
  onView: () => void
  onRetry: () => void
}

function Row({ email, retrying, retryDisabled, onView, onRetry }: RowProps) {
  const [showFull, setShowFull] = useState(false)
  const error = email.lastError ? shortenError(email.lastError) : null
  const canRetry = email.kind !== 'confirmation' && email.state === 'failed'
  return (
    <li data-email className="py-4">
      <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
        <span className="font-medium break-all">{email.to}</span>
        <span
          className={`rounded-sm px-1.5 py-0.5 text-xs font-medium ${
            email.state === 'failed' ? 'bg-alert/10 text-alert' : 'bg-paper-2 text-ink-soft'
          }`}
        >
          {t.emails.states[email.state]}
        </span>
        <time dateTime={email.createdAt} className="text-sm text-ink-soft tabular-nums">
          {formatActivityTime(email.createdAt)}
        </time>
      </div>
      <p className="mt-1 text-sm text-ink-soft">
        {t.emails.kinds[email.kind]} ·{' '}
        <Link
          to={`/admin/orders?code=${encodeURIComponent(email.orderCode)}`}
          className="font-medium text-ink underline underline-offset-4"
        >
          {email.orderCode}
        </Link>{' '}
        · {t.emails.attemptsLabel}: {t.emails.attempts(email.attempts, email.maxAttempts)}
      </p>
      <p className="mt-2">{outcomeText(email)}</p>
      {error && (
        <p className="mt-1 text-sm text-ink-soft break-words">
          {t.emails.lastError}: {showFull ? email.lastError : error.text}
          {error.shortened && (
            <>
              {' '}
              <button
                type="button"
                aria-expanded={showFull}
                onClick={() => setShowFull((value) => !value)}
                className="font-medium underline underline-offset-4 hover:text-ink"
              >
                {showFull ? t.emails.hideError : t.emails.showError}
              </button>
            </>
          )}
        </p>
      )}
      <div className="mt-3 flex flex-wrap gap-2">
        <button type="button" onClick={onView} className="btn-secondary">
          {t.emails.view}
        </button>
        {canRetry && (
          <button type="button" onClick={onRetry} disabled={retryDisabled} className="btn-secondary">
            {retrying ? t.emails.retrying : t.emails.retry}
          </button>
        )}
      </div>
    </li>
  )
}

function Skeleton() {
  return (
    <div role="status" data-skeleton className="mt-6">
      <span className="sr-only">{t.emails.loading}</span>
      <div aria-hidden="true" className="divide-y divide-rule border-y border-rule motion-safe:animate-pulse">
        {[0, 1, 2, 3].map((key) => (
          <div key={key} className="py-4">
            <div className="h-4 w-48 rounded-sm bg-paper-2" />
            <div className="mt-2 h-4 w-3/4 rounded-sm bg-paper-2" />
          </div>
        ))}
      </div>
    </div>
  )
}

/** The emails that failed or are being retried; a failed cancellation notice can be queued again. */
export function EmailsPage() {
  const queryClient = useQueryClient()
  const [viewing, setViewing] = useState<AdminEmail | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)

  const query = useInfiniteQuery({
    queryKey: adminEmailQueryKeys.list,
    queryFn: ({ pageParam }) => adminEmailsApi.list(pageParam || undefined),
    initialPageParam: '',
    getNextPageParam: (last) => last.next ?? undefined,
  })
  const emails = query.data?.pages.flatMap((page) => page.emails) ?? []

  const retry = useMutation({
    mutationFn: (email: AdminEmail) => adminEmailsApi.retry(email.id),
    onMutate: () => {
      setNotice(null)
      setProblem(null)
    },
    onSuccess: (_, email) => setNotice(t.emails.retryQueued(email.orderCode, email.kind)),
    onError: (error) => {
      const refusal = retryRefusal(error)
      setProblem(
        refusal === 'email_disabled'
          ? t.emails.disabled
          : refusal === 'email_superseded'
            ? t.emails.superseded
            : refusal
              ? t.emails.alreadyRetried
              : humanError(error),
      )
    },
    // Success or a 409 both mean the row changed under us: read the list and the tab's count again.
    onSettled: (_data, error) => {
      if (!error || retryRefusal(error)) void queryClient.invalidateQueries({ queryKey: adminEmailQueryKeys.all })
    },
  })

  return (
    <section aria-labelledby="emails-heading">
      <h2 id="emails-heading" className="font-display text-4xl">
        {t.emails.title}
      </h2>
      <p className="mt-2 max-w-prose text-ink-soft">{t.emails.intro}</p>

      {notice && (
        <p role="status" className="mt-4">
          {notice}
        </p>
      )}
      {problem && (
        <p role="alert" className="mt-4 text-alert">
          {problem}
        </p>
      )}

      {query.isPending && <Skeleton />}
      {query.isError && !query.data && (
        <LoadError
          className="mt-6 text-alert"
          message={t.emails.loadError}
          error={query.error}
          onRetry={() => void query.refetch()}
        />
      )}
      {query.data && emails.length === 0 && (
        <div className="mt-6 text-ink-soft">
          <p className="font-medium text-ink">{t.emails.empty}</p>
          <p>{t.emails.emptyHint}</p>
        </div>
      )}
      {emails.length > 0 && (
        <>
          <ul aria-label={t.emails.list} className="mt-6 divide-y divide-rule border-y border-rule">
            {emails.map((email) => (
              <Row
                key={email.id}
                email={email}
                retrying={retry.isPending && retry.variables?.id === email.id}
                retryDisabled={retry.isPending}
                onView={() => setViewing(email)}
                onRetry={() => retry.mutate(email)}
              />
            ))}
          </ul>
          {query.isFetchNextPageError && (
            <LoadError className="mt-4 text-alert" message={t.emails.loadError} error={query.error} />
          )}
          {query.hasNextPage && (
            <button
              type="button"
              onClick={() => void query.fetchNextPage()}
              disabled={query.isFetchingNextPage}
              className="btn-secondary mt-6"
            >
              {query.isFetchingNextPage ? t.emails.loadingMore : t.emails.loadMore}
            </button>
          )}
        </>
      )}

      {viewing && (
        <EmailViewerDialog
          orderId={viewing.orderId}
          open
          onClose={() => setViewing(null)}
          source={{
            queryKey: adminEmailQueryKeys.view(viewing.id),
            load: () => adminEmailsApi.view(viewing.id),
            title: t.emails.viewerTitle,
          }}
        />
      )}
    </section>
  )
}
