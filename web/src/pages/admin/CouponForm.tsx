import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm, useWatch } from 'react-hook-form'
import { t } from '../../i18n'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import {
  COUPON_KINDS,
  couponQueryKeys,
  couponSchema,
  couponsApi,
  type AdminCoupon,
  type CouponFormValues,
  type CouponInput,
  type CouponKind,
} from '../../lib/tariffs'

interface CouponFormProps {
  coupon?: AdminCoupon
  onDone: () => void
}

const kindLabel = (kind: CouponKind) => (kind === 'Percent' ? t.coupons.kindPercent : t.coupons.kindAmount)

export function CouponForm({ coupon, onDone }: CouponFormProps) {
  const queryClient = useQueryClient()
  const [serverError, setServerError] = useState<string | null>(null)
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  // Once a coupon has been used, the server keeps its terms: code, kind and value.
  const locked = (coupon?.uses ?? 0) > 0

  const {
    register,
    handleSubmit,
    control,
    formState: { errors },
  } = useForm<CouponFormValues>({
    resolver: zodResolver(couponSchema),
    defaultValues: {
      code: coupon?.code ?? '',
      kind: coupon?.kind ?? 'Percent',
      value: coupon?.value,
      maxUses: coupon?.maxUses,
      expiresOn: coupon?.expiresOn ?? '',
    },
  })
  const kind = useWatch({ control, name: 'kind' })

  const save = useMutation({
    mutationFn: (input: CouponInput) => (coupon ? couponsApi.update(coupon.id, input) : couponsApi.create(input)),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: couponQueryKeys.list })
      onDone()
    },
    onError: (error) => setServerError(isClientError(error) ? clientErrorMessage(error) : humanError(error)),
  })

  const onSubmit = (values: CouponFormValues) => {
    setServerError(null)
    save.mutate({ ...values, expiresOn: values.expiresOn === '' ? null : values.expiresOn })
  }

  const fieldError = (name: keyof CouponFormValues) =>
    errors[name] && (
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-alert">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof CouponFormValues, extra?: string) =>
    [errors[name] ? id(`${name}-error`) : undefined, extra].filter(Boolean).join(' ') || undefined
  const lockedHintId = locked ? id('locked-hint') : undefined

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      {locked && (
        <p id={id('locked-hint')} className="text-sm text-ink-soft">
          {t.couponForm.lockedHint}
        </p>
      )}

      <div>
        <label htmlFor={id('code')} className="text-sm font-medium">
          {t.couponForm.code}
        </label>
        <input
          id={id('code')}
          type="text"
          maxLength={20}
          autoCapitalize="characters"
          autoComplete="off"
          spellCheck={false}
          readOnly={locked}
          className="field uppercase"
          aria-invalid={!!errors.code}
          aria-describedby={describedBy('code', lockedHintId ?? id('code-hint'))}
          {...register('code')}
        />
        <p id={id('code-hint')} className="mt-1 text-sm text-ink-soft">
          {t.couponForm.codeHint}
        </p>
        {fieldError('code')}
      </div>

      <div className="grid grid-cols-2 gap-4">
        <div>
          <label htmlFor={id('kind')} className="text-sm font-medium">
            {t.couponForm.kind}
          </label>
          {locked ? (
            // A disabled control is not read by the form: the coupon's own kind is already its default value.
            <select
              id={id('kind')}
              disabled
              defaultValue={coupon?.kind}
              className="field"
              aria-describedby={lockedHintId}
            >
              {COUPON_KINDS.map((option) => (
                <option key={option} value={option}>
                  {kindLabel(option)}
                </option>
              ))}
            </select>
          ) : (
            <select
              id={id('kind')}
              className="field"
              aria-invalid={!!errors.kind}
              aria-describedby={describedBy('kind')}
              {...register('kind')}
            >
              {COUPON_KINDS.map((option) => (
                <option key={option} value={option}>
                  {kindLabel(option)}
                </option>
              ))}
            </select>
          )}
          {fieldError('kind')}
        </div>
        <div>
          <label htmlFor={id('value')} className="text-sm font-medium">
            {t.couponForm.value}
          </label>
          <div className="flex items-center gap-2">
            <input
              id={id('value')}
              type="number"
              inputMode="decimal"
              min={kind === 'Percent' ? 1 : 0.5}
              max={kind === 'Percent' ? 90 : 50}
              step={kind === 'Percent' ? 1 : 0.01}
              readOnly={locked}
              className="field min-w-0"
              aria-invalid={!!errors.value}
              aria-describedby={describedBy('value', lockedHintId)}
              {...register('value', { valueAsNumber: true })}
            />
            <span aria-hidden="true" className="text-ink-soft">
              {kind === 'Percent' ? '%' : '€'}
            </span>
          </div>
          {fieldError('value')}
        </div>
      </div>

      <div className="grid grid-cols-2 gap-4">
        <div>
          <label htmlFor={id('maxUses')} className="text-sm font-medium">
            {t.couponForm.maxUses}
          </label>
          <input
            id={id('maxUses')}
            type="number"
            inputMode="numeric"
            min={1}
            max={100000}
            className="field"
            aria-invalid={!!errors.maxUses}
            aria-describedby={describedBy('maxUses')}
            {...register('maxUses', { valueAsNumber: true })}
          />
          {fieldError('maxUses')}
        </div>
        <div>
          <label htmlFor={id('expiresOn')} className="text-sm font-medium">
            {t.couponForm.expiresOn}
          </label>
          <input
            id={id('expiresOn')}
            type="date"
            className="field"
            aria-invalid={!!errors.expiresOn}
            aria-describedby={describedBy('expiresOn', id('expires-hint'))}
            {...register('expiresOn')}
          />
          {fieldError('expiresOn')}
        </div>
      </div>
      <p id={id('expires-hint')} className="-mt-2 text-sm text-ink-soft">
        {t.couponForm.expiresHint}
      </p>

      {serverError && (
        <p role="alert" className="alert">
          {serverError}
        </p>
      )}

      <div className="flex justify-end gap-3 pt-2">
        <button type="button" onClick={onDone} className="btn-secondary">
          {t.admin.cancel}
        </button>
        <button type="submit" disabled={save.isPending} className="btn-primary">
          {save.isPending ? t.admin.saving : coupon ? t.couponForm.saveChanges : t.coupons.add}
        </button>
      </div>
    </form>
  )
}
