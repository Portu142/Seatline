import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm } from 'react-hook-form'
import { DemoDataWarning } from '../../components/DemoDataWarning'
import { t } from '../../i18n'
import { useDemo } from '../../lib/demo'
import {
  invalidateAccounts,
  STAFF_ROLES,
  staffSchema,
  userErrorMessage,
  userSaveKey,
  usersApi,
  type StaffInput,
} from '../../lib/users'

export function StaffForm({ onDone }: { onDone: () => void }) {
  const queryClient = useQueryClient()
  const [serverError, setServerError] = useState<string | null>(null)
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  const { publicDemo } = useDemo()
  const warningId = publicDemo ? id('demo-warning') : undefined

  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<StaffInput>({
    resolver: zodResolver(staffSchema),
    defaultValues: { displayName: '', email: '', password: '', role: STAFF_ROLES[0] },
  })

  const create = useMutation({
    mutationKey: userSaveKey,
    mutationFn: (input: StaffInput) => usersApi.create(input),
    // The variables hold the password: drop them from the cache as soon as the form is gone.
    gcTime: 0,
    onSuccess: async () => {
      await invalidateAccounts(queryClient)
      onDone()
    },
    onError: (error) => {
      setServerError(userErrorMessage(error))
      void invalidateAccounts(queryClient)
    },
  })

  const onSubmit = (values: StaffInput) => {
    setServerError(null)
    create.mutate(values)
  }

  const fieldError = (name: keyof StaffInput) =>
    errors[name] && (
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-alert">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof StaffInput, ...extra: (string | undefined)[]) =>
    [errors[name] ? id(`${name}-error`) : undefined, ...extra].filter(Boolean).join(' ') || undefined

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      {warningId && <DemoDataWarning id={warningId} />}

      <div>
        <label htmlFor={id('displayName')} className="text-sm font-medium">
          {t.staffForm.name}
        </label>
        <input
          id={id('displayName')}
          type="text"
          maxLength={80}
          autoComplete="off"
          className="field"
          aria-invalid={!!errors.displayName}
          aria-describedby={describedBy('displayName')}
          {...register('displayName')}
        />
        {fieldError('displayName')}
      </div>

      <div>
        <label htmlFor={id('email')} className="text-sm font-medium">
          {t.staffForm.email}
        </label>
        <input
          id={id('email')}
          type="email"
          maxLength={256}
          autoComplete="off"
          className="field"
          aria-invalid={!!errors.email}
          aria-describedby={describedBy('email', warningId)}
          {...register('email')}
        />
        {fieldError('email')}
      </div>

      <div>
        <label htmlFor={id('role')} className="text-sm font-medium">
          {t.staffForm.role}
        </label>
        <select
          id={id('role')}
          className="field"
          aria-invalid={!!errors.role}
          aria-describedby={describedBy('role')}
          {...register('role')}
        >
          {STAFF_ROLES.map((role) => (
            <option key={role} value={role}>
              {t.roles[role]}
            </option>
          ))}
        </select>
        {fieldError('role')}
      </div>

      <div>
        <label htmlFor={id('password')} className="text-sm font-medium">
          {t.staffForm.password}
        </label>
        <input
          id={id('password')}
          type="password"
          maxLength={128}
          autoComplete="new-password"
          className="field"
          aria-invalid={!!errors.password}
          aria-describedby={describedBy('password', id('password-hint'), warningId)}
          {...register('password')}
        />
        <p id={id('password-hint')} className="mt-1 text-sm text-ink-soft">
          {t.staffForm.passwordHint}
        </p>
        {fieldError('password')}
      </div>

      {serverError && (
        <p role="alert" className="alert">
          {serverError}
        </p>
      )}

      <div className="flex justify-end gap-3 pt-2">
        <button type="button" onClick={onDone} disabled={create.isPending} className="btn-secondary">
          {t.admin.cancel}
        </button>
        <button type="submit" disabled={create.isPending} className="btn-primary">
          {create.isPending ? t.admin.saving : t.users.add}
        </button>
      </div>
    </form>
  )
}
