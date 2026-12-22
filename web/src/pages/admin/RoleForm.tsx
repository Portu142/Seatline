import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState, type SyntheticEvent } from 'react'
import { t } from '../../i18n'
import type { Role } from '../../lib/api'
import {
  ACCOUNT_ROLES,
  invalidateAccounts,
  userErrorMessage,
  userSaveKey,
  usersApi,
  type AdminUser,
} from '../../lib/users'

interface RoleFormProps {
  user: AdminUser
  onDone: () => void
}

export function RoleForm({ user, onDone }: RoleFormProps) {
  const queryClient = useQueryClient()
  const [chosen, setChosen] = useState<Role | null>(null)
  // Until a role is picked the select follows the account, which a reread may have changed.
  const role = chosen ?? user.role
  const [serverError, setServerError] = useState<string | null>(null)
  const uid = useId()

  const save = useMutation({
    mutationKey: userSaveKey,
    mutationFn: () => usersApi.changeRole(user.id, role),
    onSuccess: async () => {
      await invalidateAccounts(queryClient)
      onDone()
    },
    onError: (error) => {
      setServerError(userErrorMessage(error))
      void invalidateAccounts(queryClient)
    },
  })

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault()
    setServerError(null)
    save.mutate()
  }

  return (
    <form onSubmit={onSubmit} className="space-y-4">
      <p id={`${uid}-warning`}>{t.roleForm.signOutWarning(user.displayName)}</p>
      <div>
        <label htmlFor={`${uid}-role`} className="text-sm font-medium">
          {t.roleForm.role}
        </label>
        <select
          id={`${uid}-role`}
          value={role}
          onChange={(event) => setChosen(event.target.value as Role)}
          className="field"
          aria-describedby={`${uid}-warning ${uid}-hints`}
        >
          {ACCOUNT_ROLES.map((option) => (
            <option key={option} value={option}>
              {t.roles[option]}
            </option>
          ))}
        </select>
        <p id={`${uid}-hints`} role="status" className="mt-1 text-sm font-medium">
          {role === 'admin' && user.role !== 'admin' && <span className="block">{t.roleForm.adminWarning}</span>}
          {/* Anyone can register any email, so a customer account may not belong to who it says. */}
          {user.role === 'customer' && role !== 'customer' && (
            <span className="block">{t.roleForm.unverifiedWarning(user.displayName)}</span>
          )}
        </p>
      </div>

      {serverError && (
        <p role="alert" className="alert">
          {serverError}
        </p>
      )}

      <div className="flex justify-end gap-3 pt-2">
        <button type="button" onClick={onDone} disabled={save.isPending} className="btn-secondary">
          {t.admin.cancel}
        </button>
        <button type="submit" disabled={save.isPending || role === user.role} className="btn-primary">
          {save.isPending ? t.admin.saving : t.roleForm.save}
        </button>
      </div>
    </form>
  )
}
