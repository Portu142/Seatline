import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode, type Ref } from 'react'
import { useForm, useWatch } from 'react-hook-form'
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router'
import { z } from '../../lib/zod'
import { useAuth } from '../../auth/useAuth'
import { LoadError } from '../../components/LoadError'
import { PlanEditor } from '../../components/PlanEditor'
import { t } from '../../i18n'
import { ApiError } from '../../lib/api'
import { clearDraft, draftKey, readDraft, writeDraft, type HallDraft } from '../../lib/hallDraft'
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
  const { pathname, search: query } = useLocation()
  const key = useDraftKey()(pathname + query)
  if (id) return <EditHall key={key} id={id} storageKey={key} />
  return from ? <CopyHall key={key} from={from} storageKey={key} /> : <NewHall key={key} storageKey={key} />
}

/** Where the signed-in person's draft for an address is kept. */
function useDraftKey() {
  const { user } = useAuth()
  return (address: string) => draftKey(user?.id ?? '', address)
}

/** The draft left in this tab when the page opens. `round` changes when it is discarded, to start the editor again. */
function useStoredDraft(storageKey: string) {
  const [draft, setDraft] = useState(() => readDraft(storageKey))
  const [round, setRound] = useState(0)
  const discard = () => {
    clearDraft(storageKey)
    setDraft(null)
    setRound(round + 1)
  }
  return { draft, round, discard }
}

const START_PLAN = newPlan()

function NewHall({ storageKey }: { storageKey: string }) {
  const { draft, round, discard } = useStoredDraft(storageKey)
  return (
    <HallEditor
      key={round}
      startPlan={START_PLAN}
      storageKey={storageKey}
      draft={draft}
      onDiscard={discard}
      focusHeading={round > 0}
    />
  )
}

function EditHall({ id, storageKey }: { id: string; storageKey: string }) {
  const { draft, round, discard } = useStoredDraft(storageKey)
  const hall = useQuery(hallQuery(id))
  // Only without data: a hall that cannot be read again must not take away what has been drawn.
  if (!hall.data) {
    return (
      <NotReady failed={hall.isError ? [hall] : []}>
        {draft?.plan && <DuplicateLink hallId={id} plan={draft.plan} storageKey={storageKey} />}
      </NotReady>
    )
  }
  return (
    <HallEditor
      key={round}
      hall={hall.data}
      deleted={isGone(hall.error)}
      startPlan={hall.data.plan}
      storageKey={storageKey}
      draft={draft}
      onDiscard={discard}
      focusHeading={round > 0}
    />
  )
}

function CopyHall({ from, storageKey }: { from: string; storageKey: string }) {
  const location = useLocation()
  const navigate = useNavigate()
  const { user } = useAuth()
  const { draft, round, discard } = useStoredDraft(storageKey)
  // The drawing somebody could not save in its own hall. It comes as a draft, or in the history without storage.
  const [carried] = useState(() => carriedPlan(location.state, user?.id))
  const drawing = draft?.plan ?? carried
  // Read once: going back to this entry, or another person here, must not find it. Before the guard reads the entry.
  useLayoutEffect(() => {
    if (location.state) void navigate(location, { replace: true, state: null })
  }, [location, navigate])
  const source = useQuery({ ...hallQuery(from), enabled: !drawing })
  // Read again even when it is cached: the name proposed has to be free now.
  const halls = useQuery({ queryKey: hallQueryKeys.list, queryFn: hallsApi.list, refetchOnMount: 'always' })
  const startPlan = drawing ?? source.data?.plan
  const ready = !!startPlan && !!halls.data && halls.isFetchedAfterMount
  // Until the editor is there to ask.
  useLeaveGuard(!ready && !!(drawing || draft), text.confirmLeave, () => clearDraft(storageKey))
  if (!ready) {
    const missing = [...(startPlan ? [] : [source]), ...(halls.data ? [] : [halls])]
    return <NotReady failed={missing.filter((query) => query.isError)} />
  }
  return (
    <HallEditor
      key={round}
      startPlan={startPlan}
      startName={hallName(freeHallName(halls.data))}
      unsaved={!!drawing}
      storageKey={storageKey}
      draft={draft?.carried ? null : draft}
      onDiscard={discard}
      focusHeading={round > 0}
    />
  )
}

/** What `DuplicateLink` leaves in the history when there is no storage; only for the person who drew it. */
function carriedPlan(state: unknown, userId: string | undefined): string[] | null {
  if (typeof state !== 'object' || state === null) return null
  const { plan, drawnBy } = state as Record<string, unknown>
  return userId !== undefined && drawnBy === userId && isPlan(plan) ? plan : null
}

interface DuplicateLinkProps {
  hallId: string
  /** The hall's name as shown, when it is known. */
  name?: string
  /** The unsaved drawing to take along; without it the copy starts from the saved plan. */
  plan?: string[]
  /** Where the draft of the page with the link is kept. */
  storageKey: string
  describedBy?: string
  /** The draft now belongs to the copy. */
  onMoved?: () => void
  ref?: Ref<HTMLAnchorElement>
}

function DuplicateLink({ hallId, name, plan, storageKey, describedBy, onMoved, ref }: DuplicateLinkProps) {
  const keyOf = useDraftKey()
  const { user } = useAuth()
  const navigate = useNavigate()
  const to = `/admin/halls/new?from=${hallId}`
  return (
    <Link
      ref={ref}
      to={to}
      onClick={(event) => {
        // In another tab the copy starts from the saved plan, and the drawing stays here.
        if (!plan || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return
        if (writeDraft(keyOf(to), { plan, carried: true })) {
          clearDraft(storageKey)
          onMoved?.()
          return
        }
        event.preventDefault()
        void navigate(to, { state: { plan, drawnBy: user?.id } })
      }}
      aria-label={name && t.halls.duplicateLabel(name)}
      aria-describedby={describedBy}
      className="btn-secondary"
      {...(plan ? KEEPS_CHANGES : {})}
    >
      {t.halls.duplicateAction}
    </Link>
  )
}

interface NotReadyProps {
  failed: { error: unknown; refetch: () => unknown }[]
  /** Another way on when the hall is gone. */
  children?: ReactNode
}

function NotReady({ failed, children }: NotReadyProps) {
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
        {children && <p className="mt-2 text-sm text-ink-soft">{text.hallGone}</p>}
        <div className="mt-4 flex flex-wrap gap-3">
          <Link to={LIST} className="btn-secondary">
            {text.back}
          </Link>
          {children}
        </div>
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
/** As the server counts them: accents joined to their letter, no spaces around, and each run of spaces inside as one. */
const nameLength = (name: string) => name.normalize('NFC').trim().replace(/\s+/g, ' ').length
const nameSchema = z.object({
  name: z
    .string()
    .refine((name) => nameLength(name) > 0, text.errors.nameMissing)
    .refine((name) => nameLength(name) <= NAME_MAX, text.errors.nameTooLong),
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
  /** Somebody else deleted the hall while it was open. */
  deleted?: boolean
  /** Where the unsaved changes are kept in case the session ends. */
  storageKey: string
  /** The changes recovered from there. */
  draft: HallDraft | null
  onDiscard: () => void
  /** The editor starts again after a button in it was pressed, which took the focus away. */
  focusHeading: boolean
}

function HallEditor({
  hall,
  startPlan,
  startName = '',
  unsaved = false,
  deleted = false,
  storageKey,
  draft,
  onDiscard,
  focusHeading,
}: HallEditorProps) {
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  const heading = useRef<HTMLHeadingElement>(null)
  const saveButton = useRef<HTMLButtonElement>(null)
  const duplicateLink = useRef<HTMLAnchorElement>(null)
  const [saveError, setSaveError] = useState<string | null>(null)

  /** What has been drawn here. Until then the plan follows the server's; after it, no answer replaces it. */
  const [drawn, setDrawn] = useState<string[] | null>(draft?.plan ?? null)
  const plan = drawn ?? startPlan
  const planChanged = unsaved || (drawn !== null && !samePlan(drawn, startPlan))

  const [firstName] = useState(startName)
  const shownName = hall ? hallName(hall.name) : firstName
  const {
    register,
    handleSubmit,
    control,
    setError,
    setValue,
    formState: { errors },
  } = useForm<{ name: string }>({
    resolver: zodResolver(nameSchema),
    defaultValues: { name: shownName },
    values: { name: shownName },
    resetOptions: { keepDirtyValues: true, keepErrors: true },
  })
  // Set as if typed, so the hall's own name does not replace it when the hall is read again.
  const [recoveredName] = useState(draft?.name)
  useEffect(() => {
    if (recoveredName !== undefined) setValue('name', recoveredName, { shouldDirty: true })
  }, [recoveredName, setValue])
  const name = useWatch({ control, name: 'name' })
  const nameChanged = name !== shownName

  const planLocked = !!hall?.planLocked
  // Somebody who is already typing keeps the field: the server refuses, and nothing typed disappears.
  const nameLocked = !!hall && hall.upcomingScreenings > 0 && !nameChanged
  const problem = planProblem(plan)
  /** The hall got its first screening after this was drawn. */
  const drawingLocked = planLocked && planChanged

  /** The changes were saved, given up or moved to a copy: from then on none is kept here. */
  const settled = useRef(false)
  const forgetDraft = () => {
    // A save can end after somebody left, and by then the draft there is another one.
    if (settled.current) return
    settled.current = true
    clearDraft(storageKey)
  }
  /** The hall these changes started from. */
  const base = useRef(draft?.base)
  /** The first render still has the hall's own name: a draft with only a name is not yet back in the form. */
  const nameApplied = useRef(recoveredName === undefined)
  const storedName = hall?.name
  useEffect(() => {
    if (name === recoveredName) nameApplied.current = true
    if (settled.current || !nameApplied.current) return
    if (!nameChanged && !planChanged) {
      base.current = undefined
      clearDraft(storageKey)
      return
    }
    base.current ??= storedName === undefined ? undefined : { name: storedName, plan: startPlan }
    writeDraft(storageKey, {
      ...(nameChanged ? { name } : {}),
      ...(planChanged ? { plan } : {}),
      base: base.current,
    })
  }, [storageKey, nameChanged, planChanged, name, recoveredName, plan, storedName, startPlan])
  /** Somebody saved the hall after the recovered changes were started. */
  const changedSince =
    !!hall && !!draft?.base && (hall.name !== draft.base.name || !samePlan(hall.plan, draft.base.plan))

  const left = useRef(false)
  const releaseGuard = useLeaveGuard(nameChanged || planChanged, text.confirmLeave, () => {
    left.current = true
    forgetDraft()
  })

  useEffect(() => {
    if (focusHeading) heading.current?.focus()
  }, [focusHeading])

  // Set at once, before the button is drawn disabled.
  const submitted = useRef(false)

  const save = useMutation({
    mutationFn: (input: HallInput) => (hall ? hallsApi.update(hall.id, input) : hallsApi.create(input)),
    // Without a connection the request fails at once and says so, instead of waiting for one.
    networkMode: 'always',
    onSuccess: () => {
      forgetDraft()
      void invalidateHalls(queryClient)
    },
    onSettled: () => {
      submitted.current = false
    },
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
  const gone = !!hall && (deleted || isGone(save.error))
  const canSave = !gone && (!(planLocked && nameLocked) || drawingLocked)

  // The browser drops the focus from the button while it is disabled.
  useEffect(() => {
    if (!save.error || (document.activeElement && document.activeElement !== document.body)) return
    if (saveButton.current && !saveButton.current.disabled) saveButton.current.focus()
    else duplicateLink.current?.focus()
  }, [save.error])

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
    if (problem || drawingLocked || gone || submitted.current) return
    submitted.current = true
    setSaveError(null)
    save.mutate(
      // What nobody touched goes as the server has it, so it never counts as a change.
      { name: hall && name.trim() === shownName ? hall.name : name, plan },
      // Only while the page is still open: somebody who left during the save stays where they went.
      {
        onSuccess: () => {
          if (!left.current) releaseGuard(() => void navigate(LIST, { replace: true }))
        },
      },
    )
  }

  return (
    <section aria-labelledby={id('heading')}>
      <h2 ref={heading} id={id('heading')} tabIndex={-1} className="font-display text-4xl [overflow-wrap:anywhere]">
        {hall ? t.halls.editLabel(shownName) : text.newTitle}
      </h2>

      <form
        id={id('form')}
        onSubmit={(event) => void handleSubmit(onSubmit)(event)}
        noValidate
        className="mt-6 max-w-md"
      >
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
        {draft && (nameChanged || planChanged) && (
          <div className="mb-4 flex flex-wrap items-center gap-x-4 gap-y-2">
            <p className="text-sm">
              {draft.plan ? text.planRecovered : text.nameRecovered}
              {changedSince && ` ${text.hallChanged}`}
            </p>
            <button type="button" onClick={onDiscard} disabled={saving} className="btn-secondary">
              {text.discard}
            </button>
          </div>
        )}
        {(planLocked || gone) && (
          <p id={id('locked')} className="mb-4 max-w-prose text-sm text-ink-soft">
            {gone ? `${t.halls.gone} ${text.hallGone}` : drawingLocked ? text.drawingLocked : text.planLocked}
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
        {hall && (planLocked || gone) && (
          <DuplicateLink
            ref={duplicateLink}
            hallId={hall.id}
            name={shownName}
            plan={drawingLocked || gone ? plan : undefined}
            storageKey={storageKey}
            describedBy={id('locked')}
            onMoved={() => {
              settled.current = true
            }}
          />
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
