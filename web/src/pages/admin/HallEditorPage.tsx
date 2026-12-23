import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect, useId, useRef, useState } from 'react'
import { useForm, useWatch } from 'react-hook-form'
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router'
import { z } from 'zod'
import { LoadError } from '../../components/LoadError'
import { PlanEditor } from '../../components/PlanEditor'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { hallName } from '../../lib/hallNames'
import {
  freeHallName,
  hallQueryKeys,
  hallRefusal,
  hallsApi,
  invalidateHalls,
  type AdminHall,
  type HallInput,
} from '../../lib/halls'
import { isPlan, newPlan, planProblem, samePlan } from '../../lib/planEditor'
import { KEEPS_CHANGES, useLeaveGuard } from '../../lib/useLeaveGuard'

const text = t.halls.editor
const LIST = '/admin/halls'

const isGone = (error: unknown) => error instanceof ApiError && error.status === 404

/** One hall as the server has it now. */
const hallQuery = (id: string) => ({
  queryKey: hallQueryKeys.detail(id),
  queryFn: () => hallsApi.get(id),
  retry: (failures: number, error: unknown) => !isGone(error) && failures < 1,
})

/** `/admin/halls/:id` edits a hall, `/admin/halls/new` draws one and `?from=<id>` starts it as a copy of another. */
export function HallEditorPage() {
  const { id } = useParams()
  const [search] = useSearchParams()
  const from = search.get('from')
  if (id) return <EditHall key={id} id={id} />
  return from ? <CopyHall key={from} from={from} /> : <HallEditor key="new" startPlan={START_PLAN} />
}

const START_PLAN = newPlan()

function EditHall({ id }: { id: string }) {
  const hall = useQuery(hallQuery(id))
  // Only without data: a hall that cannot be read again must not take away what has been drawn.
  if (!hall.data) return <NotReady failed={hall.isError ? [hall] : []} />
  return <HallEditor hall={hall.data} startPlan={hall.data.plan} />
}

function CopyHall({ from }: { from: string }) {
  const location = useLocation()
  // The drawing somebody could not save in its own hall.
  const [drawing] = useState(() => {
    const plan = (location.state as { plan?: unknown } | null)?.plan
    return isPlan(plan) ? plan : null
  })
  const source = useQuery({ ...hallQuery(from), enabled: !drawing })
  // Read again even when it is cached: the name proposed has to be free now.
  const halls = useQuery({ queryKey: hallQueryKeys.list, queryFn: hallsApi.list, refetchOnMount: 'always' })
  const startPlan = drawing ?? source.data?.plan
  if (!startPlan || !halls.data || !halls.isFetchedAfterMount) {
    const missing = [...(startPlan ? [] : [source]), ...(halls.data ? [] : [halls])]
    return <NotReady failed={missing.filter((query) => query.isError)} />
  }
  return <HallEditor startPlan={startPlan} startName={hallName(freeHallName(halls.data))} unsaved={!!drawing} />
}

function NotReady({ failed }: { failed: { error: unknown; refetch: () => unknown }[] }) {
  if (failed.length === 0) {
    return (
      <p role="status" className="text-ink-soft">
        {text.loading}
      </p>
    )
  }
  if (failed.some((query) => isGone(query.error))) {
    return (
      <div>
        <p role="alert" className="text-alert">
          {t.halls.gone}
        </p>
        <Link to={LIST} className="btn-secondary mt-4 inline-block">
          {text.back}
        </Link>
      </div>
    )
  }
  return (
    <LoadError
      className="text-alert"
      error={failed[0].error}
      onRetry={() => failed.forEach((query) => void query.refetch())}
    />
  )
}

const NAME_MAX = 40
const nameSchema = z.object({
  name: z
    .string()
    .refine((name) => name.trim().length > 0, text.errors.nameMissing)
    .refine((name) => name.trim().length <= NAME_MAX, text.errors.nameTooLong),
})

interface HallEditorProps {
  /** The hall to edit, as the server has it now; a new one is created when it is left out. */
  hall?: AdminHall
  /** What the plan is until somebody draws. */
  startPlan: string[]
  /** The name proposed for a new hall; only the first one counts. */
  startName?: string
  /** `startPlan` is already work that would be lost. */
  unsaved?: boolean
}

function HallEditor({ hall, startPlan, startName = '', unsaved = false }: HallEditorProps) {
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  const saveButton = useRef<HTMLButtonElement>(null)
  const duplicateLink = useRef<HTMLAnchorElement>(null)
  const [saveError, setSaveError] = useState<string | null>(null)

  /** What has been drawn here. Until then the plan follows the server's; after it, no answer replaces it. */
  const [drawn, setDrawn] = useState<string[] | null>(null)
  const plan = drawn ?? startPlan
  const planChanged = unsaved || (drawn !== null && !samePlan(drawn, startPlan))

  const [firstName] = useState(startName)
  const shownName = hall ? hallName(hall.name) : firstName
  const {
    register,
    handleSubmit,
    control,
    setError,
    formState: { errors },
  } = useForm<{ name: string }>({
    resolver: zodResolver(nameSchema),
    defaultValues: { name: shownName },
    values: { name: shownName },
    resetOptions: { keepDirtyValues: true, keepErrors: true },
  })
  const nameChanged = useWatch({ control, name: 'name' }) !== shownName

  const planLocked = !!hall?.planLocked
  // Somebody who is already typing keeps the field: the server refuses, and nothing typed disappears.
  const nameLocked = !!hall && hall.upcomingScreenings > 0 && !nameChanged
  const problem = planProblem(plan)
  /** The hall got its first screening after this was drawn. */
  const drawingLocked = planLocked && planChanged
  const canSave = !(planLocked && nameLocked) || drawingLocked

  useLeaveGuard(nameChanged || planChanged, text.confirmLeave)

  const save = useMutation({
    mutationFn: (input: HallInput) => (hall ? hallsApi.update(hall.id, input) : hallsApi.create(input)),
    // Without a connection the request fails at once and says so, instead of waiting for one.
    networkMode: 'always',
    onSuccess: () => void invalidateHalls(queryClient),
    onError: (error) => {
      const refused = error instanceof ApiError && error.status === 400 ? error.body?.errors : null
      const fields = typeof refused === 'object' && refused !== null ? refused : {}
      if ('Name' in fields) setError('name', { message: text.errors.nameRefused }, { shouldFocus: true })
      if ('Plan' in fields) setSaveError(text.errors.planRefused)
      else if (!('Name' in fields)) setSaveError(hallRefusal(error))

      if (!(error instanceof ApiError) || (error.status !== 409 && error.status !== 404)) return
      if (hall && error.body?.reason === 'has_screenings') {
        queryClient.setQueryData<AdminHall>(hallQueryKeys.detail(hall.id), (now) => now && { ...now, planLocked: true })
      }
      void invalidateHalls(queryClient)
    },
  })
  const saving = save.isPending

  // The browser drops the focus from the button while it is disabled.
  const wasSaving = useRef(false)
  useEffect(() => {
    if (wasSaving.current && !saving && (!document.activeElement || document.activeElement === document.body)) {
      if (saveButton.current && !saveButton.current.disabled) saveButton.current.focus()
      else duplicateLink.current?.focus()
    }
    wasSaving.current = saving
  }, [saving])

  const draw = useCallback(
    (edit: (plan: string[]) => string[]) => {
      if (saving) return
      setDrawn((current) => {
        const before = current ?? startPlan
        const after = edit(before)
        return after === before ? current : after
      })
    },
    [saving, startPlan],
  )

  const onSubmit = ({ name }: { name: string }) => {
    if (problem || drawingLocked || saving) return
    setSaveError(null)
    save.mutate(
      // What nobody touched goes as the server has it, so it never counts as a change.
      { name: hall && name.trim() === shownName ? hall.name : name, plan },
      // Only while the page is still open: somebody who left during the save stays where they went.
      { onSuccess: () => navigate(LIST, { replace: true }) },
    )
  }

  return (
    <section aria-labelledby={id('heading')}>
      <h2 id={id('heading')} className="font-display text-4xl [overflow-wrap:anywhere]">
        {hall ? t.halls.editLabel(shownName) : text.newTitle}
      </h2>

      <form id={id('form')} onSubmit={handleSubmit(onSubmit)} noValidate className="mt-6 max-w-md">
        {nameLocked ? (
          <dl>
            <dt className="text-sm font-medium">{text.name}</dt>
            <dd className="mt-1 [overflow-wrap:anywhere]">{shownName}</dd>
            <dd className="mt-1 text-sm text-ink-soft">{t.halls.refusals.has_upcoming_screenings}</dd>
          </dl>
        ) : (
          <>
            <label htmlFor={id('name')} className="text-sm font-medium">
              {text.name}
            </label>
            <input
              id={id('name')}
              type="text"
              autoComplete="off"
              readOnly={saving}
              className="field"
              aria-invalid={!!errors.name}
              aria-describedby={errors.name ? id('name-error') : undefined}
              {...register('name')}
            />
            {errors.name && (
              <p id={id('name-error')} className="mt-1 text-sm text-alert">
                {errors.name.message}
              </p>
            )}
          </>
        )}
      </form>

      <div className="mt-6">
        {planLocked && (
          <p id={id('locked')} className="mb-4 max-w-prose text-sm text-ink-soft">
            {drawingLocked ? text.drawingLocked : text.planLocked}
          </p>
        )}
        <PlanEditor plan={plan} onChange={draw} readOnly={planLocked} />
      </div>

      {problem && (
        <p id={id('problem')} className="mt-4 text-sm text-alert">
          {problem}
        </p>
      )}
      {saveError && (
        <p role="alert" className="mt-4 alert">
          {saveError}
        </p>
      )}
      <div className="mt-4 flex flex-wrap justify-end gap-3">
        <Link to={LIST} className="btn-secondary">
          {canSave ? t.admin.cancel : text.back}
        </Link>
        {hall && planLocked && (
          <Link
            ref={duplicateLink}
            to={`/admin/halls/new?from=${hall.id}`}
            state={drawingLocked ? { plan } : undefined}
            aria-label={t.halls.duplicateLabel(shownName)}
            aria-describedby={id('locked')}
            className="btn-secondary"
            {...(drawingLocked ? KEEPS_CHANGES : {})}
          >
            {t.halls.duplicateAction}
          </Link>
        )}
        {canSave && (
          <button
            ref={saveButton}
            type="submit"
            form={id('form')}
            disabled={saving || !!problem || drawingLocked}
            aria-describedby={problem ? id('problem') : undefined}
            className="btn-primary"
          >
            {saving ? t.admin.saving : hall ? text.save : t.halls.add}
          </button>
        )}
      </div>
    </section>
  )
}
