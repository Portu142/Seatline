import { zodResolver } from '@hookform/resolvers/zod'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { useForm } from 'react-hook-form'
import { t } from '../../i18n'
import { clientErrorMessage, humanError, isClientError } from '../../lib/errors'
import {
  tariffQueryKeys,
  tariffsApi,
  ticketTypeSchema,
  type AdminTicketType,
  type TicketTypeFormValues,
  type TicketTypeInput,
} from '../../lib/tariffs'

interface TariffFormProps {
  ticketType?: AdminTicketType
  onDone: () => void
}

export function TariffForm({ ticketType, onDone }: TariffFormProps) {
  const queryClient = useQueryClient()
  const [serverError, setServerError] = useState<string | null>(null)
  const uid = useId()
  const id = (name: string) => `${uid}-${name}`
  const isDefault = ticketType?.isDefault === true

  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<TicketTypeFormValues>({
    resolver: zodResolver(ticketTypeSchema),
    defaultValues: {
      name: ticketType?.name ?? '',
      nameEs: ticketType?.nameEs ?? '',
      discountPercent: ticketType?.discountPercent,
      requiresProof: ticketType?.requiresProof ?? false,
      sortOrder: ticketType?.sortOrder,
    },
  })

  const save = useMutation({
    mutationFn: (input: TicketTypeInput) =>
      ticketType ? tariffsApi.update(ticketType.id, input) : tariffsApi.create(input),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: tariffQueryKeys.list })
      onDone()
    },
    onError: (error) => setServerError(isClientError(error) ? clientErrorMessage(error) : humanError(error)),
  })

  const onSubmit = (values: TicketTypeFormValues) => {
    setServerError(null)
    save.mutate(values)
  }

  const fieldError = (name: keyof TicketTypeFormValues) =>
    errors[name] && (
      <p id={id(`${name}-error`)} className="mt-1 text-sm text-alert">
        {errors[name].message}
      </p>
    )
  const describedBy = (name: keyof TicketTypeFormValues, extra?: string) =>
    [errors[name] ? id(`${name}-error`) : undefined, extra].filter(Boolean).join(' ') || undefined

  return (
    <form onSubmit={handleSubmit(onSubmit)} noValidate className="space-y-4">
      <p className="text-sm text-ink-soft">{t.tariffForm.languagesHint}</p>

      <div>
        <label htmlFor={id('name')} className="text-sm font-medium">
          {t.tariffForm.name}
        </label>
        <input
          id={id('name')}
          type="text"
          maxLength={40}
          className="field"
          aria-invalid={!!errors.name}
          aria-describedby={describedBy('name')}
          {...register('name')}
        />
        {fieldError('name')}
      </div>

      <div>
        <label htmlFor={id('nameEs')} className="text-sm font-medium">
          {t.tariffForm.nameEs}
        </label>
        <input
          id={id('nameEs')}
          type="text"
          maxLength={40}
          className="field"
          aria-invalid={!!errors.nameEs}
          aria-describedby={describedBy('nameEs')}
          {...register('nameEs')}
        />
        {fieldError('nameEs')}
      </div>

      <div className="grid grid-cols-2 gap-4">
        <div>
          <label htmlFor={id('discountPercent')} className="text-sm font-medium">
            {t.tariffForm.discount}
          </label>
          <input
            id={id('discountPercent')}
            type="number"
            inputMode="numeric"
            min={0}
            max={90}
            readOnly={isDefault}
            className="field"
            aria-invalid={!!errors.discountPercent}
            aria-describedby={describedBy('discountPercent', isDefault ? id('default-hint') : undefined)}
            {...register('discountPercent', { valueAsNumber: true })}
          />
          {fieldError('discountPercent')}
        </div>
        <div>
          <label htmlFor={id('sortOrder')} className="text-sm font-medium">
            {t.tariffForm.sortOrder}
          </label>
          <input
            id={id('sortOrder')}
            type="number"
            inputMode="numeric"
            min={0}
            className="field"
            aria-invalid={!!errors.sortOrder}
            aria-describedby={describedBy('sortOrder')}
            {...register('sortOrder', { valueAsNumber: true })}
          />
          {fieldError('sortOrder')}
        </div>
      </div>
      {isDefault && (
        <p id={id('default-hint')} className="text-sm text-ink-soft">
          {t.tariffForm.defaultHint}
        </p>
      )}

      <div className="flex items-center gap-2">
        <input id={id('requiresProof')} type="checkbox" className="size-4" {...register('requiresProof')} />
        <label htmlFor={id('requiresProof')} className="text-sm font-medium">
          {t.tariffForm.requiresProof}
        </label>
      </div>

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
          {save.isPending ? t.admin.saving : ticketType ? t.tariffForm.saveChanges : t.tariffs.add}
        </button>
      </div>
    </form>
  )
}
