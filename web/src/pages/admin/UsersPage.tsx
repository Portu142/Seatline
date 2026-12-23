import { keepPreviousData, useIsMutating, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useEffect, useRef, useState } from 'react'
import { Dialog } from '../../components/Dialog'
import { LoadError } from '../../components/LoadError'
import { t } from '../../i18n'
import type { Role } from '../../lib/api'
import {
  ACCOUNT_ROLES,
  formatAccountDate,
  formatLastSeen,
  invalidateAccounts,
  userErrorMessage,
  userQueryKeys,
  userSaveKey,
  usersApi,
  type AdminUser,
} from '../../lib/users'
import { RoleForm } from './RoleForm'
import { StaffForm } from './StaffForm'

type Editing = { kind: 'new' } | { kind: 'role'; user: AdminUser } | null

const SEARCH_DELAY_MS = 300

export function UsersPage() {
  const queryClient = useQueryClient()
  const [typed, setTyped] = useState('')
  const [search, setSearch] = useState('')
  const [role, setRole] = useState<Role | ''>('')
  const [page, setPage] = useState(1)
  const [editing, setEditing] = useState<Editing>(null)
  const [actionError, setActionError] = useState<string | null>(null)
  const searchRef = useRef<HTMLInputElement>(null)
  const saving = useIsMutating({ mutationKey: userSaveKey }) > 0

  useEffect(() => {
    const value = typed.trim()
    if (value === search) return
    const timer = setTimeout(() => {
      setSearch(value)
      setPage(1)
    }, SEARCH_DELAY_MS)
    return () => clearTimeout(timer)
  }, [typed, search])

  const params = { search, role, page }
  const users = useQuery({
    queryKey: userQueryKeys.list(params),
    queryFn: () => usersApi.list(params),
    placeholderData: keepPreviousData,
  })

  const pageCount = users.data ? Math.max(1, Math.ceil(users.data.total / users.data.pageSize)) : 1
  // A change can empty the last page (an account leaves the role filtered on).
  if (users.data && !users.isFetching && page > pageCount) setPage(pageCount)

  const toggle = useMutation({
    mutationFn: (user: AdminUser) => (user.active ? usersApi.deactivate(user.id) : usersApi.activate(user.id)),
    onSuccess: () => invalidateAccounts(queryClient),
    onError: (error) => {
      setActionError(userErrorMessage(error))
      void invalidateAccounts(queryClient)
    },
  })

  const onToggle = (user: AdminUser) => {
    if (user.active && !window.confirm(t.users.confirmDeactivate(user.displayName))) return
    setActionError(null)
    toggle.mutate(user)
  }

  const clearFilters = () => {
    setTyped('')
    setSearch('')
    setRole('')
    setPage(1)
    // The button that was pressed is about to disappear.
    searchRef.current?.focus()
  }

  const actionClass = 'rounded-md px-2 py-1 text-sm font-medium hover:text-ink'
  const actions = (user: AdminUser) => {
    if (user.locked) {
      return (
        <span className="inline-block px-2 py-1 text-sm text-ink-soft">
          {user.locked === 'self' ? t.users.ownAccount : t.users.demoAccount}
        </span>
      )
    }
    return (
      <>
        <button
          type="button"
          onClick={() => {
            setActionError(null)
            setEditing({ kind: 'role', user })
          }}
          aria-label={t.users.changeRoleLabel(user.displayName)}
          className={`${actionClass} text-ink`}
        >
          {t.users.changeRole}
        </button>
        <button
          type="button"
          onClick={() => onToggle(user)}
          disabled={toggle.isPending}
          aria-label={user.active ? t.users.deactivateLabel(user.displayName) : t.users.activateLabel(user.displayName)}
          className={`${actionClass} ${user.active ? 'text-alert' : 'text-ink'} disabled:opacity-60`}
        >
          {user.active ? t.users.deactivateAction : t.users.activateAction}
        </button>
      </>
    )
  }

  const statusText = (user: AdminUser) => (user.active ? t.users.active : t.users.inactive)
  const rows = users.data?.users ?? []
  const total = users.data?.total
  // The account as the list has it now; the one the dialog was opened with once the list no longer holds it.
  const roleUser = editing?.kind === 'role' ? (rows.find((user) => user.id === editing.user.id) ?? editing.user) : null

  return (
    <section aria-labelledby="users-heading">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 id="users-heading" className="font-display text-4xl">
          {t.admin.users}
        </h2>
        <button type="button" onClick={() => setEditing({ kind: 'new' })} className="btn-primary">
          {t.users.add}
        </button>
      </div>

      <div className="mt-4 flex flex-wrap items-end gap-3">
        <div className="min-w-0 grow sm:max-w-md">
          <label htmlFor="users-search" className="text-sm font-medium">
            {t.users.search}
          </label>
          <input
            ref={searchRef}
            id="users-search"
            type="search"
            value={typed}
            onChange={(event) => setTyped(event.target.value)}
            autoComplete="off"
            className="field h-11"
          />
        </div>
        <div className="w-full sm:w-56">
          <label htmlFor="users-role" className="text-sm font-medium">
            {t.users.role}
          </label>
          <select
            id="users-role"
            value={role}
            onChange={(event) => {
              setRole(event.target.value as Role | '')
              setPage(1)
            }}
            className="field h-11"
          >
            <option value="">{t.users.allRoles}</option>
            {ACCOUNT_ROLES.map((option) => (
              <option key={option} value={option}>
                {t.roles[option]}
              </option>
            ))}
          </select>
        </div>
      </div>

      {actionError && (
        <p role="alert" className="mt-4 alert">
          {actionError}
        </p>
      )}

      {users.isPending && (
        <p role="status" className="mt-6 text-ink-soft">
          {t.users.loading}
        </p>
      )}
      {users.isError && (
        <LoadError className="mt-6 text-alert" error={users.error} onRetry={() => void users.refetch()} />
      )}
      {/* Always mounted, so a screen reader hears each new result; only the empty message is also shown. */}
      <p data-testid="users-summary" role="status" className={total === 0 ? 'mt-6 text-ink-soft' : 'sr-only'}>
        {total === undefined ? '' : total === 0 ? t.users.noResults : t.users.count(total)}
      </p>
      {total === 0 && (search || role) && (
        <button
          type="button"
          onClick={clearFilters}
          className="mt-2 text-sm font-medium text-ink-soft underline underline-offset-4"
        >
          {t.users.clearFilters}
        </button>
      )}
      {rows.length > 0 && (
        <>
          <ul className="mt-4 divide-y divide-rule border-y border-rule md:hidden" aria-label={t.users.caption}>
            {rows.map((user) => (
              <li key={user.id} className="py-3 [overflow-wrap:anywhere]">
                <p className="font-medium text-ink">{user.displayName}</p>
                <p className="text-sm text-ink-soft">{user.email}</p>
                <p className="text-sm text-ink-soft">
                  {t.roles[user.role]}
                  {' · '}
                  {statusText(user)}
                </p>
                <p className="text-sm text-ink-soft">
                  {t.users.created}: {formatAccountDate(user.createdAt)}
                </p>
                <p className="text-sm text-ink-soft">
                  {t.users.lastSeen}: {formatLastSeen(user.lastSeenAt)}
                </p>
                <div className="-ml-2 mt-1">{actions(user)}</div>
              </li>
            ))}
          </ul>
          <table className="mt-4 hidden w-full text-left text-sm md:table">
            <caption className="sr-only">{t.users.caption}</caption>
            <thead className="text-ink-soft">
              <tr className="border-b border-rule">
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.users.name}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.users.email}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.users.roleColumn}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.users.status}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.users.created}
                </th>
                <th scope="col" className="py-2 pr-3 font-medium">
                  {t.users.lastSeen}
                </th>
                <th scope="col" className="py-2 font-medium">
                  <span className="sr-only">{t.admin.actions}</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {rows.map((user) => (
                <tr key={user.id} className="border-b border-rule">
                  <td className="py-2 pr-3 font-medium text-ink [overflow-wrap:anywhere]">{user.displayName}</td>
                  <td className="py-2 pr-3 [overflow-wrap:anywhere]">{user.email}</td>
                  <td className="py-2 pr-3">{t.roles[user.role]}</td>
                  <td className="py-2 pr-3">{statusText(user)}</td>
                  <td className="py-2 pr-3 lg:whitespace-nowrap">{formatAccountDate(user.createdAt)}</td>
                  <td className="py-2 pr-3 lg:whitespace-nowrap">{formatLastSeen(user.lastSeenAt)}</td>
                  <td className="py-2 text-right lg:whitespace-nowrap">{actions(user)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      )}

      {pageCount > 1 && (
        <nav aria-label={t.users.pages} className="mt-4 flex items-center justify-between gap-3">
          <button type="button" onClick={() => setPage(page - 1)} disabled={page <= 1} className="btn-secondary">
            {t.users.previous}
          </button>
          <p role="status" className="text-sm text-ink-soft">
            {t.users.pageOf(page, pageCount)}
          </p>
          <button
            type="button"
            onClick={() => setPage(page + 1)}
            disabled={page >= pageCount}
            className="btn-secondary"
          >
            {t.users.next}
          </button>
        </nav>
      )}

      <Dialog
        open={editing !== null}
        onClose={() => setEditing(null)}
        locked={saving}
        title={editing?.kind === 'role' ? t.roleForm.title : t.users.add}
      >
        {editing?.kind === 'new' && <StaffForm onDone={() => setEditing(null)} />}
        {roleUser && <RoleForm key={roleUser.id} user={roleUser} onDone={() => setEditing(null)} />}
      </Dialog>
    </section>
  )
}
