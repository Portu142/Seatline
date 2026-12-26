import { zodResolver } from '@hookform/resolvers/zod'
import { useState } from 'react'
import { useForm } from 'react-hook-form'
import { Navigate, useLocation, useNavigate } from 'react-router'
import { z } from '../lib/zod'
import { useAuth } from '../auth/useAuth'
import { t } from '../i18n'
import { type Role } from '../lib/api'
import { clientErrorMessage, humanError, isClientError } from '../lib/errors'

const loginSchema = z.object({
  email: z.email(t.login.invalidEmail),
  password: z.string().min(1, t.login.missingPassword),
})

type LoginForm = z.infer<typeof loginSchema>

const DEMO_PASSWORD: string = import.meta.env.VITE_DEMO_PASSWORD ?? 'Seatline2026!'

const demoAccounts: { role: Role; email: string }[] = [
  { role: 'customer', email: 'customer@seatline.dev' },
  { role: 'admin', email: 'admin@seatline.dev' },
  { role: 'validator', email: 'validator@seatline.dev' },
]

/** Restart the short yellow wash that shows which fields the app just filled in. */
function flashFilled(ids: string[]) {
  for (const id of ids) {
    const input = document.getElementById(id)
    if (!input) continue
    input.classList.remove('just-filled')
    void input.offsetWidth
    input.classList.add('just-filled')
  }
}

function loginErrorMessage(error: unknown): string {
  if (!isClientError(error)) return humanError(error)
  if (error.body?.title === 'Account locked') return t.errors.locked
  if (error.body?.title === 'Account deactivated') return t.errors.deactivated
  return error.status === 401 ? t.login.wrongCredentials : clientErrorMessage(error)
}

export function LoginPage() {
  const { status, login } = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const [serverError, setServerError] = useState<string | null>(null)
  const from = (location.state as { from?: string } | null)?.from ?? '/account'

  const {
    register,
    handleSubmit,
    setValue,
    formState: { errors, isSubmitting },
  } = useForm<LoginForm>({ resolver: zodResolver(loginSchema), defaultValues: { email: '', password: '' } })

  if (status === 'authenticated') return <Navigate to={from} replace />

  const onSubmit = async ({ email, password }: LoginForm) => {
    setServerError(null)
    try {
      await login(email, password)
      navigate(from, { replace: true })
    } catch (error) {
      setServerError(loginErrorMessage(error))
    }
  }

  const fillDemo = (email: string) => {
    setValue('email', email, { shouldValidate: true })
    setValue('password', DEMO_PASSWORD, { shouldValidate: true })
    flashFilled(['email', 'password'])
  }

  return (
    <div className="grid gap-12 py-12 md:grid-cols-[minmax(0,24rem)_minmax(0,22rem)] md:justify-between">
      <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-5">
        <h1 className="mb-8 font-display text-6xl">{t.login.title}</h1>
        <div>
          <label htmlFor="email" className="text-sm font-medium">
            {t.login.email}
          </label>
          <input
            id="email"
            type="email"
            autoComplete="email"
            className="field"
            aria-invalid={!!errors.email}
            aria-describedby={errors.email ? 'email-error' : undefined}
            {...register('email')}
          />
          {errors.email && (
            <p id="email-error" className="mt-1 text-sm text-alert">
              {errors.email.message}
            </p>
          )}
        </div>

        <div>
          <label htmlFor="password" className="text-sm font-medium">
            {t.login.password}
          </label>
          <input
            id="password"
            type="password"
            autoComplete="current-password"
            className="field"
            aria-invalid={!!errors.password}
            aria-describedby={errors.password ? 'password-error' : undefined}
            {...register('password')}
          />
          {errors.password && (
            <p id="password-error" className="mt-1 text-sm text-alert">
              {errors.password.message}
            </p>
          )}
        </div>

        {serverError && (
          <p role="alert" className="alert">
            {serverError}
          </p>
        )}

        <button type="submit" disabled={isSubmitting} className="btn-primary w-full">
          {isSubmitting ? t.login.submitting : t.login.submit}
        </button>
      </form>

      <section aria-labelledby="demo-accounts" className="md:pt-2">
        <h2 id="demo-accounts" className="text-lg font-semibold">
          {t.login.demoTitle}
        </h2>
        <p className="mt-1 text-sm text-ink-soft">{t.login.demoIntro(DEMO_PASSWORD)}</p>
        <ul className="mt-5 border-t border-rule">
          {demoAccounts.map((account) => (
            <li key={account.email} className="border-b border-rule">
              <button
                type="button"
                onClick={() => fillDemo(account.email)}
                className="group flex w-full items-baseline justify-between gap-4 px-1 py-4 text-left"
              >
                <span className="font-display text-2xl">{t.roles[account.role]}</span>
                <span className="text-right text-sm text-ink-soft transition-[color,transform] duration-200 ease-out group-hover:-translate-x-1 group-hover:text-ink">
                  {t.login.demoHints[account.role]}
                </span>
              </button>
            </li>
          ))}
        </ul>
      </section>
    </div>
  )
}
